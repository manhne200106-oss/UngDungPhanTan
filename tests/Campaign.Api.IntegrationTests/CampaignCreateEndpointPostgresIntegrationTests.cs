using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Campaign.Api.Configuration;
using Campaign.Api.Services;
using Infrastructure.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Shared.DTOs.Campaigns;
using Shared.Enums;

namespace Campaign.Api.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class CampaignCreateEndpointPostgresIntegrationTests
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task CreateCampaign_ValidCsvAcrossMultipleBatches_PersistsCampaignAndAllDeliveries()
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignName = $"P4.3-Success-{Guid.NewGuid():N}";

        await using var factory = CreateFactory(connectionString, o => o.InsertBatchSize = 2);
        using var client = factory.CreateClient();

        try
        {
            const string csv = """
                email,name
                u1@example.com,User 1
                u2@example.com,User 2
                u3@example.com,User 3
                u4@example.com,User 4
                u5@example.com,User 5
                """;

            using var form = CreateForm(campaignName, csv);
            var response = await client.PostAsync("/api/campaigns", form);

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var created = await response.Content.ReadFromJsonAsync<CampaignSummaryResponse>(WebJsonOptions);
            Assert.NotNull(created);
            Assert.Equal(CampaignStatus.Ready, created.Status);
            Assert.Equal(5, created.TotalRecipients);
            Assert.Equal($"/api/campaigns/{created.Id}", response.Headers.Location?.OriginalString);

            await using var db = CreateDbContext(connectionString);
            var dbCampaign = await db.Campaigns.AsNoTracking().SingleAsync(c => c.Id == created.Id);
            Assert.Equal(CampaignStatus.Ready, dbCampaign.Status);
            Assert.Equal(5, dbCampaign.TotalRecipients);

            var deliveries = await db.Deliveries.AsNoTracking().Where(d => d.CampaignId == created.Id).ToListAsync();
            Assert.Equal(5, deliveries.Count);
            Assert.All(deliveries, d =>
            {
                Assert.Equal(DeliveryStatus.Pending, d.Status);
                Assert.Equal(0, d.AttemptCount);
                Assert.Equal(3, d.MaxAttempts);
                Assert.Equal(0, d.ClaimVersion);
            });
        }
        finally
        {
            await CleanupCampaignByNameAsync(connectionString, campaignName);
        }
    }

    [Fact]
    public async Task CreateCampaign_InvalidEmailInFirstBatch_RollsBackAndLeavesNoRows()
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignName = $"P4.3-InvalidBatch1-{Guid.NewGuid():N}";

        await using var factory = CreateFactory(connectionString, o => o.InsertBatchSize = 2);
        using var client = factory.CreateClient();

        try
        {
            const string csv = """
                email,name
                u1@example.com,User 1
                bad-email,Bad
                """;

            using var form = CreateForm(campaignName, csv);
            var response = await client.PostAsync("/api/campaigns", form);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            await AssertNoCampaignOrDeliveriesAsync(connectionString, campaignName);
        }
        finally
        {
            await CleanupCampaignByNameAsync(connectionString, campaignName);
        }
    }

    [Fact]
    public async Task CreateCampaign_InvalidEmailInSecondBatch_RollsBackFirstBatchCompletely()
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignName = $"P4.3-InvalidBatch2-{Guid.NewGuid():N}";

        await using var factory = CreateFactory(connectionString, o => o.InsertBatchSize = 2);
        using var client = factory.CreateClient();

        try
        {
            const string csv = """
                email,name
                u1@example.com,User 1
                u2@example.com,User 2
                invalid-row-3,User 3
                u4@example.com,User 4
                """;

            using var form = CreateForm(campaignName, csv);
            var response = await client.PostAsync("/api/campaigns", form);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            await AssertNoCampaignOrDeliveriesAsync(connectionString, campaignName);
        }
        finally
        {
            await CleanupCampaignByNameAsync(connectionString, campaignName);
        }
    }

    [Fact]
    public async Task CreateCampaign_DuplicateEmailInSecondBatch_RollsBackFirstBatchCompletely()
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignName = $"P4.3-DupBatch2-{Guid.NewGuid():N}";

        await using var factory = CreateFactory(connectionString, o => o.InsertBatchSize = 2);
        using var client = factory.CreateClient();

        try
        {
            const string csv = """
                email,name
                u1@example.com,User 1
                u2@example.com,User 2
                U1@EXAMPLE.COM,Duplicate
                """;

            using var form = CreateForm(campaignName, csv);
            var response = await client.PostAsync("/api/campaigns", form);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            await AssertNoCampaignOrDeliveriesAsync(connectionString, campaignName);
        }
        finally
        {
            await CleanupCampaignByNameAsync(connectionString, campaignName);
        }
    }

    [Fact]
    public async Task CreateCampaign_ExceedsMaxRecipients_RollsBackCompletely()
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignName = $"P4.3-MaxRecipients-{Guid.NewGuid():N}";

        await using var factory = CreateFactory(connectionString, o =>
        {
            o.InsertBatchSize = 2;
            o.MaxRecipients = 4;
        });
        using var client = factory.CreateClient();

        try
        {
            const string csv = """
                email,name
                u1@example.com,1
                u2@example.com,2
                u3@example.com,3
                u4@example.com,4
                u5@example.com,5
                """;

            using var form = CreateForm(campaignName, csv);
            var response = await client.PostAsync("/api/campaigns", form);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            await AssertNoCampaignOrDeliveriesAsync(connectionString, campaignName);
        }
        finally
        {
            await CleanupCampaignByNameAsync(connectionString, campaignName);
        }
    }

    [Fact]
    public async Task CreateCampaign_CancellationMidBatch_RollsBackCompletely()
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignName = $"P4.3-Cancel-{Guid.NewGuid():N}";
        using var cts = new CancellationTokenSource();

        await using var db = CreateDbContext(connectionString);
        var options = Options.Create(new CsvUploadOptions { InsertBatchSize = 2 });
        var cancellingParser = new CancellingAfterFirstBatchParser(cts);
        var service = new CampaignService(db, cancellingParser, options);

        try
        {
            var request = new CreateCampaignRequest
            {
                Name = campaignName,
                Subject = "Subject",
                Body = "<p>Body</p>",
                SenderEmail = "noreply@example.com",
                SenderName = "System"
            };

            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                service.CreateCampaignAsync(request, Stream.Null, cts.Token));

            await AssertNoCampaignOrDeliveriesAsync(connectionString, campaignName);
        }
        finally
        {
            await CleanupCampaignByNameAsync(connectionString, campaignName);
        }
    }

    [Fact]
    public async Task CreateCampaign_DatabaseUniqueViolationInSecondBatch_RollsBackCompletely()
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignName = $"P4.3-DbFailure-{Guid.NewGuid():N}";

        await using var db = CreateDbContext(connectionString);
        var options = Options.Create(new CsvUploadOptions { InsertBatchSize = 2 });
        var duplicateEmittingParser = new DuplicateBatchEmittingParser();
        var service = new CampaignService(db, duplicateEmittingParser, options);

        try
        {
            var request = new CreateCampaignRequest
            {
                Name = campaignName,
                Subject = "Subject",
                Body = "<p>Body</p>",
                SenderEmail = "noreply@example.com",
                SenderName = "System"
            };

            await Assert.ThrowsAsync<DbUpdateException>(() =>
                service.CreateCampaignAsync(request, Stream.Null, CancellationToken.None));

            await AssertNoCampaignOrDeliveriesAsync(connectionString, campaignName);
        }
        finally
        {
            await CleanupCampaignByNameAsync(connectionString, campaignName);
        }
    }

    private static string GetRequiredTestConnectionString()
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__TestConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Missing required environment variable 'ConnectionStrings__TestConnection'. " +
                "Configure a dedicated PostgreSQL test database (for example 'bulk_notification_test' with migrations applied) " +
                "and set 'ConnectionStrings__TestConnection' before running integration tests.");
        }

        return connectionString;
    }

    private static WebApplicationFactory<Program> CreateFactory(
        string connectionString,
        Action<CsvUploadOptions>? configureCsv = null)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
                if (configureCsv is not null)
                {
                    builder.ConfigureServices(services =>
                    {
                        services.Configure(configureCsv);
                    });
                }
            });
    }

    private static BulkNotificationDbContext CreateDbContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<BulkNotificationDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        return new BulkNotificationDbContext(options);
    }

    private static MultipartFormDataContent CreateForm(string campaignName, string csvContent)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(campaignName), "name" },
            { new StringContent("P4.3 Subject"), "subject" },
            { new StringContent("<h1>Hello</h1>"), "body" },
            { new StringContent("noreply@example.com"), "senderEmail" },
            { new StringContent("Bulk System"), "senderName" }
        };

        var fileContent = new ByteArrayContent(Encoding.UTF8.GetBytes(csvContent));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(fileContent, "file", "recipients.csv");
        return form;
    }

    private static async Task AssertNoCampaignOrDeliveriesAsync(string connectionString, string campaignName)
    {
        await using var db = CreateDbContext(connectionString);
        var campaignIds = await db.Campaigns
            .AsNoTracking()
            .Where(c => c.Name == campaignName)
            .Select(c => c.Id)
            .ToListAsync();

        Assert.Empty(campaignIds);
    }

    private static async Task CleanupCampaignByNameAsync(string connectionString, string campaignName)
    {
        await using var db = CreateDbContext(connectionString);
        var campaignIds = await db.Campaigns
            .Where(c => c.Name == campaignName)
            .Select(c => c.Id)
            .ToListAsync();

        if (campaignIds.Count == 0)
        {
            return;
        }

        await db.Deliveries.Where(d => campaignIds.Contains(d.CampaignId)).ExecuteDeleteAsync();
        await db.Campaigns.Where(c => campaignIds.Contains(c.Id)).ExecuteDeleteAsync();
    }

    private sealed class CancellingAfterFirstBatchParser(CancellationTokenSource cts) : ICsvRecipientParser
    {
        public async Task<CsvParseResult> ParseAsync(
            Stream csvStream,
            Func<IReadOnlyList<ParsedRecipient>, CancellationToken, Task> onBatchAsync,
            CancellationToken cancellationToken)
        {
            await onBatchAsync(
                [new ParsedRecipient("first@example.com", "First"), new ParsedRecipient("second@example.com", "Second")],
                cancellationToken);

            cts.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return new CsvParseResult(2, []);
        }
    }

    private sealed class DuplicateBatchEmittingParser : ICsvRecipientParser
    {
        public async Task<CsvParseResult> ParseAsync(
            Stream csvStream,
            Func<IReadOnlyList<ParsedRecipient>, CancellationToken, Task> onBatchAsync,
            CancellationToken cancellationToken)
        {
            await onBatchAsync(
                [new ParsedRecipient("dup@example.com", "First")],
                cancellationToken);

            await onBatchAsync(
                [new ParsedRecipient("DUP@EXAMPLE.COM", "Second")],
                cancellationToken);

            return new CsvParseResult(2, []);
        }
    }
}
