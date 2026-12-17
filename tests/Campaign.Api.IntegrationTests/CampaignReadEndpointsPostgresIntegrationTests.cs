using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Infrastructure.Data;
using Infrastructure.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Shared.Common;
using Shared.DTOs.Campaigns;
using Shared.DTOs.Deliveries;
using Shared.Enums;
using CampaignEntity = Infrastructure.Entities.Campaign;

namespace Campaign.Api.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class CampaignReadEndpointsPostgresIntegrationTests
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task GetCampaigns_WhenDatabaseIsEmpty_ReturnsEmptyPagedResult()
    {
        await using var harness = await PostgresTransactionalHarness.CreateAsync();

        var response = await harness.Client.GetAsync("/api/campaigns");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<PagedResult<CampaignSummaryResponse>>(WebJsonOptions);
        Assert.NotNull(result);
        Assert.Empty(result.Items);
        Assert.Equal(1, result.Page);
        Assert.Equal(20, result.PageSize);
        Assert.Equal(0, result.TotalCount);
        Assert.Equal(0, result.TotalPages);
        Assert.False(result.HasPreviousPage);
        Assert.False(result.HasNextPage);
    }

    [Fact]
    public async Task GetCampaigns_WithData_SupportsPaginationFilterOrdering_AndExcludesBody()
    {
        await using var harness = await PostgresTransactionalHarness.CreateAsync();

        var t1 = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2026, 12, 1, 11, 0, 0, TimeSpan.Zero);

        var c1 = new CampaignEntity
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            Name = "Welcome 100% Promo",
            Subject = "Welcome Subject",
            Body = "<p>SECRET_HTML_BODY_1</p>",
            SenderEmail = "noreply@example.com",
            SenderName = "Bulk System",
            Status = CampaignStatus.Processing,
            TotalRecipients = 4,
            CreatedAt = t2,
            StartedAt = t2
        };

        var c2 = new CampaignEntity
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000002"),
            Name = "Newsletter_Dec",
            Subject = "Monthly Update",
            Body = "<p>SECRET_HTML_BODY_2</p>",
            SenderEmail = "news@example.com",
            SenderName = "News",
            Status = CampaignStatus.Processing,
            TotalRecipients = 2,
            CreatedAt = t2, // Same CreatedAt as c1 to verify deterministic tie-break by Id ASC
            StartedAt = t2
        };

        var c3 = new CampaignEntity
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000003"),
            Name = "NewsletterXDec",
            Subject = "Done",
            Body = "<p>SECRET_HTML_BODY_3</p>",
            SenderEmail = "done@example.com",
            SenderName = "Done",
            Status = CampaignStatus.Completed,
            TotalRecipients = 1,
            CreatedAt = t1,
            StartedAt = t1,
            CompletedAt = t1.AddMinutes(5)
        };

        harness.SeedDbContext.Campaigns.AddRange(c1, c2, c3);
        harness.SeedDbContext.Deliveries.AddRange(
            CreateDelivery(c1.Id, "a@test.com", "Alice", DeliveryStatus.Sent, t2),
            CreateDelivery(c1.Id, "b@test.com", "Bob", DeliveryStatus.Sent, t2),
            CreateDelivery(c1.Id, "c@test.com", "Charlie", DeliveryStatus.Failed, t2),
            CreateDelivery(c1.Id, "d@test.com", "Dave", DeliveryStatus.Queued, t2),
            CreateDelivery(c2.Id, "e@test.com", "Eve", DeliveryStatus.Pending, t2),
            CreateDelivery(c2.Id, "f@test.com", "Frank", DeliveryStatus.Sending, t2),
            CreateDelivery(c3.Id, "g@test.com", "Grace", DeliveryStatus.Sent, t1)
        );
        await harness.SeedDbContext.SaveChangesAsync();

        // 1. Page 1 with pageSize=2 -> expects [c1, c2], TotalCount=3, TotalPages=2
        var page1Response = await harness.Client.GetAsync("/api/campaigns?page=1&pageSize=2");
        Assert.Equal(HttpStatusCode.OK, page1Response.StatusCode);

        var rawJson = await page1Response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("\"body\"", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SECRET_HTML_BODY", rawJson);

        var page1 = JsonSerializer.Deserialize<PagedResult<CampaignSummaryResponse>>(rawJson, WebJsonOptions)!;
        Assert.Equal(3, page1.TotalCount);
        Assert.Equal(2, page1.TotalPages);
        Assert.False(page1.HasPreviousPage);
        Assert.True(page1.HasNextPage);
        Assert.Equal(2, page1.Items.Count);
        Assert.Equal(c1.Id, page1.Items[0].Id);
        Assert.Equal(c2.Id, page1.Items[1].Id);

        // Verify statistics & computed properties on c1 (2 Sent, 1 Failed, 1 Queued out of 4)
        Assert.Equal(4, page1.Items[0].TotalRecipients);
        Assert.Equal(2, page1.Items[0].SentCount);
        Assert.Equal(1, page1.Items[0].FailedCount);
        Assert.Equal(1, page1.Items[0].RemainingCount);
        Assert.Equal(75.0, page1.Items[0].ProgressPercentage);

        // 2. Page 2 -> expects [c3]
        var page2 = await harness.Client.GetFromJsonAsync<PagedResult<CampaignSummaryResponse>>(
            "/api/campaigns?page=2&pageSize=2", WebJsonOptions);
        Assert.NotNull(page2);
        Assert.Single(page2.Items);
        Assert.Equal(c3.Id, page2.Items[0].Id);
        Assert.True(page2.HasPreviousPage);
        Assert.False(page2.HasNextPage);

        // 3. Filter by status=Completed
        var completed = await harness.Client.GetFromJsonAsync<PagedResult<CampaignSummaryResponse>>(
            "/api/campaigns?status=Completed", WebJsonOptions);
        Assert.NotNull(completed);
        Assert.Single(completed.Items);
        Assert.Equal(c3.Id, completed.Items[0].Id);

        // 4. Filter by search containing literal '%' (must escape wildcard properly and match only c1)
        var percentSearch = await harness.Client.GetFromJsonAsync<PagedResult<CampaignSummaryResponse>>(
            $"/api/campaigns?search={Uri.EscapeDataString("100%")}", WebJsonOptions);
        Assert.NotNull(percentSearch);
        Assert.Single(percentSearch.Items);
        Assert.Equal(c1.Id, percentSearch.Items[0].Id);

        // 5. Filter by search containing literal '_' (must escape wildcard properly and match c2, NOT c3 "NewsletterXDec")
        var underscoreSearch = await harness.Client.GetFromJsonAsync<PagedResult<CampaignSummaryResponse>>(
            $"/api/campaigns?search={Uri.EscapeDataString("Newsletter_Dec")}", WebJsonOptions);
        Assert.NotNull(underscoreSearch);
        Assert.Single(underscoreSearch.Items);
        Assert.Equal(c2.Id, underscoreSearch.Items[0].Id);

        // 6. Page greater than TotalPages -> returns 200 OK with empty items and accurate paging metadata
        var outOfRangePage = await harness.Client.GetFromJsonAsync<PagedResult<CampaignSummaryResponse>>(
            "/api/campaigns?page=99&pageSize=2", WebJsonOptions);
        Assert.NotNull(outOfRangePage);
        Assert.Empty(outOfRangePage.Items);
        Assert.Equal(99, outOfRangePage.Page);
        Assert.Equal(2, outOfRangePage.PageSize);
        Assert.Equal(3, outOfRangePage.TotalCount);
        Assert.Equal(2, outOfRangePage.TotalPages);
        Assert.True(outOfRangePage.HasPreviousPage);
        Assert.False(outOfRangePage.HasNextPage);
    }

    [Fact]
    public async Task GetCampaignById_WhenExists_ReturnsDetailWithBodyAndAllSixStatusCounts()
    {
        await using var harness = await PostgresTransactionalHarness.CreateAsync();
        var now = DateTimeOffset.UtcNow;

        var campaign = new CampaignEntity
        {
            Id = Guid.NewGuid(),
            Name = "Detail Test",
            Subject = "Subject Detail",
            Body = "<html><body><h1>Full HTML</h1></body></html>",
            SenderEmail = "sender@example.com",
            SenderName = "Sender",
            Status = CampaignStatus.Processing,
            TotalRecipients = 8,
            CreatedAt = now,
            StartedAt = now
        };

        harness.SeedDbContext.Campaigns.Add(campaign);
        harness.SeedDbContext.Deliveries.AddRange(
            CreateDelivery(campaign.Id, "p@test.com", null, DeliveryStatus.Pending, now),
            CreateDelivery(campaign.Id, "q@test.com", null, DeliveryStatus.Queued, now),
            CreateDelivery(campaign.Id, "s1@test.com", null, DeliveryStatus.Sending, now),
            CreateDelivery(campaign.Id, "r@test.com", null, DeliveryStatus.Retrying, now),
            CreateDelivery(campaign.Id, "ok1@test.com", null, DeliveryStatus.Sent, now),
            CreateDelivery(campaign.Id, "ok2@test.com", null, DeliveryStatus.Sent, now),
            CreateDelivery(campaign.Id, "ok3@test.com", null, DeliveryStatus.Sent, now),
            CreateDelivery(campaign.Id, "err@test.com", null, DeliveryStatus.Failed, now)
        );
        await harness.SeedDbContext.SaveChangesAsync();

        var response = await harness.Client.GetAsync($"/api/campaigns/{campaign.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var detail = await response.Content.ReadFromJsonAsync<CampaignDetailResponse>(WebJsonOptions);
        Assert.NotNull(detail);
        Assert.Equal(campaign.Id, detail.Id);
        Assert.Equal(campaign.Body, detail.Body);
        Assert.Equal(50.0, detail.ProgressPercentage); // (3 Sent + 1 Failed) / 8 = 50%

        Assert.Equal(8, detail.Statistics.TotalRecipients);
        Assert.Equal(1, detail.Statistics.PendingCount);
        Assert.Equal(1, detail.Statistics.QueuedCount);
        Assert.Equal(1, detail.Statistics.SendingCount);
        Assert.Equal(1, detail.Statistics.RetryingCount);
        Assert.Equal(3, detail.Statistics.SentCount);
        Assert.Equal(1, detail.Statistics.FailedCount);
        Assert.Equal(37.5, detail.Statistics.SuccessRate); // 3 / 8 = 37.5%
    }

    [Fact]
    public async Task GetCampaignById_WhenNotExists_Returns404ProblemDetails()
    {
        await using var harness = await PostgresTransactionalHarness.CreateAsync();
        var missingId = Guid.NewGuid();

        var response = await harness.Client.GetAsync($"/api/campaigns/{missingId}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(404, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("CAMPAIGN_NOT_FOUND", doc.RootElement.GetProperty("errorCode").GetString());
        Assert.True(doc.RootElement.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task GetCampaignDeliveries_WithData_SupportsFilterSearchPagination_AndExcludesInternalFields()
    {
        await using var harness = await PostgresTransactionalHarness.CreateAsync();
        var t0 = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

        var campaign = new CampaignEntity
        {
            Id = Guid.NewGuid(),
            Name = "Deliveries Test",
            Subject = "Subj",
            Body = "<p>Body</p>",
            SenderEmail = "s@example.com",
            SenderName = "S",
            Status = CampaignStatus.Processing,
            TotalRecipients = 3,
            CreatedAt = t0
        };

        var d1 = CreateDelivery(campaign.Id, "Alice.Smith@Example.com", "Alice Smith", DeliveryStatus.Failed, t0);
        d1.ClaimVersion = 4;
        d1.LeaseExpiresAt = t0.AddMinutes(2);
        d1.ErrorMessage = "550 User unknown";

        var d2 = CreateDelivery(campaign.Id, "bob@example.com", "Bob Jones", DeliveryStatus.Sent, t0.AddSeconds(1));
        d2.ClaimVersion = 2;
        d2.SentAt = t0.AddSeconds(2);

        var d3 = CreateDelivery(campaign.Id, "alice_two@example.com", "Alice Two", DeliveryStatus.Failed, t0.AddSeconds(2));
        var d4 = CreateDelivery(campaign.Id, "alicextwo@example.com", "Alice X Two", DeliveryStatus.Failed, t0.AddSeconds(3));

        harness.SeedDbContext.Campaigns.Add(campaign);
        harness.SeedDbContext.Deliveries.AddRange(d1, d2, d3, d4);
        await harness.SeedDbContext.SaveChangesAsync();

        // Filter by status=Failed, search=ALICE (case-insensitive), page=1, pageSize=1
        var response = await harness.Client.GetAsync(
            $"/api/campaigns/{campaign.Id}/deliveries?status=Failed&search=ALICE&page=1&pageSize=1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var rawJson = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("claimVersion", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("leaseExpiresAt", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("normalizedEmail", rawJson, StringComparison.OrdinalIgnoreCase);

        var page1 = JsonSerializer.Deserialize<PagedResult<DeliveryResponse>>(rawJson, WebJsonOptions)!;
        Assert.Equal(3, page1.TotalCount);
        Assert.Equal(3, page1.TotalPages);
        Assert.True(page1.HasNextPage);
        Assert.False(page1.HasPreviousPage);
        Assert.Single(page1.Items);
        Assert.Equal(d1.Id, page1.Items[0].Id);
        Assert.Equal("550 User unknown", page1.Items[0].ErrorMessage);

        // Search containing literal '_' must match only d3 ("alice_two"), not d4 ("alicextwo")
        var underscoreSearch = await harness.Client.GetFromJsonAsync<PagedResult<DeliveryResponse>>(
            $"/api/campaigns/{campaign.Id}/deliveries?search={Uri.EscapeDataString("alice_two")}", WebJsonOptions);
        Assert.NotNull(underscoreSearch);
        Assert.Single(underscoreSearch.Items);
        Assert.Equal(d3.Id, underscoreSearch.Items[0].Id);

        // Page greater than TotalPages -> returns 200 OK with empty items and accurate metadata
        var outOfRangePage = await harness.Client.GetFromJsonAsync<PagedResult<DeliveryResponse>>(
            $"/api/campaigns/{campaign.Id}/deliveries?page=99&pageSize=2", WebJsonOptions);
        Assert.NotNull(outOfRangePage);
        Assert.Empty(outOfRangePage.Items);
        Assert.Equal(99, outOfRangePage.Page);
        Assert.Equal(2, outOfRangePage.PageSize);
        Assert.Equal(4, outOfRangePage.TotalCount);
        Assert.Equal(2, outOfRangePage.TotalPages);
        Assert.True(outOfRangePage.HasPreviousPage);
        Assert.False(outOfRangePage.HasNextPage);
    }

    [Fact]
    public async Task GetCampaignDeliveries_WhenCampaignNotExists_Returns404ProblemDetails()
    {
        await using var harness = await PostgresTransactionalHarness.CreateAsync();
        var missingId = Guid.NewGuid();

        var response = await harness.Client.GetAsync($"/api/campaigns/{missingId}/deliveries");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(404, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("CAMPAIGN_NOT_FOUND", doc.RootElement.GetProperty("errorCode").GetString());
    }

    private static Delivery CreateDelivery(
        Guid campaignId,
        string email,
        string? name,
        DeliveryStatus status,
        DateTimeOffset createdAt)
    {
        return new Delivery
        {
            Id = Guid.NewGuid(),
            CampaignId = campaignId,
            RecipientEmail = email,
            RecipientName = name,
            Status = status,
            AttemptCount = status is DeliveryStatus.Sent or DeliveryStatus.Failed ? 1 : 0,
            MaxAttempts = 3,
            ClaimVersion = 1,
            CreatedAt = createdAt,
            UpdatedAt = createdAt
        };
    }

    /// <summary>
    /// Isolates each integration test inside a single rolled-back PostgreSQL transaction
    /// so real queries execute against PostgreSQL without altering or leaving test data.
    /// </summary>
    private sealed class PostgresTransactionalHarness : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;
        private readonly NpgsqlTransaction _transaction;
        private readonly WebApplicationFactory<Program> _factory;
        private bool _clientDisposed;
        private bool _factoryDisposed;
        private bool _seedContextDisposed;
        private bool _transactionRolledBack;
        private bool _transactionDisposed;
        private bool _connectionDisposed;

        public BulkNotificationDbContext SeedDbContext { get; }
        public HttpClient Client { get; }

        private PostgresTransactionalHarness(
            NpgsqlConnection connection,
            NpgsqlTransaction transaction,
            BulkNotificationDbContext seedDbContext,
            WebApplicationFactory<Program> factory,
            HttpClient client)
        {
            _connection = connection;
            _transaction = transaction;
            SeedDbContext = seedDbContext;
            _factory = factory;
            Client = client;
        }

        public static async Task<PostgresTransactionalHarness> CreateAsync()
        {
            var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__TestConnection");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    "Missing required environment variable 'ConnectionStrings__TestConnection'. " +
                    "Configure a dedicated PostgreSQL test database (for example 'bulk_notification_test' with migrations applied) " +
                    "and set 'ConnectionStrings__TestConnection' before running integration tests.");
            }

            NpgsqlConnection? connection = null;
            NpgsqlTransaction? transaction = null;
            BulkNotificationDbContext? seedContext = null;
            WebApplicationFactory<Program>? factory = null;
            HttpClient? client = null;

            try
            {
                connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync();
                transaction = await connection.BeginTransactionAsync();

                var seedOptions = new DbContextOptionsBuilder<BulkNotificationDbContext>()
                    .UseNpgsql(connection)
                    .Options;
                seedContext = new BulkNotificationDbContext(seedOptions);
                await seedContext.Database.UseTransactionAsync(transaction);

                var sharedConnection = connection;
                var sharedTransaction = transaction;

                factory = new WebApplicationFactory<Program>()
                    .WithWebHostBuilder(builder =>
                    {
                        builder.UseEnvironment("Development");
                        builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
                        builder.ConfigureServices(services =>
                        {
                            services.RemoveAll<DbContextOptions<BulkNotificationDbContext>>();
                            services.RemoveAll<IDbContextOptionsConfiguration<BulkNotificationDbContext>>();
                            services.RemoveAll<BulkNotificationDbContext>();

                            services.AddScoped(_ =>
                            {
                                var options = new DbContextOptionsBuilder<BulkNotificationDbContext>()
                                    .UseNpgsql(sharedConnection)
                                    .Options;
                                var ctx = new BulkNotificationDbContext(options);
                                ctx.Database.UseTransaction(sharedTransaction);
                                return ctx;
                            });
                        });
                    });

                client = factory.CreateClient();
                return new PostgresTransactionalHarness(connection, transaction, seedContext, factory, client);
            }
            catch
            {
                await DisposeQuietlyAsync(client);
                await DisposeAsyncQuietly(factory);
                await DisposeAsyncQuietly(seedContext);
                await RollbackAndDisposeTransactionQuietlyAsync(transaction, connection);
                await DisposeAsyncQuietly(connection);
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            var exceptions = new List<Exception>();

            await RunCleanupStepAsync(
                _clientDisposed,
                () =>
                {
                    Client.Dispose();
                    return ValueTask.CompletedTask;
                },
                () => _clientDisposed = true,
                exceptions);

            await RunCleanupStepAsync(
                _factoryDisposed,
                () => _factory.DisposeAsync(),
                () => _factoryDisposed = true,
                exceptions);

            await RunCleanupStepAsync(
                _seedContextDisposed,
                () => SeedDbContext.DisposeAsync(),
                () => _seedContextDisposed = true,
                exceptions);

            await RunCleanupStepAsync(
                _transactionRolledBack,
                async () =>
                {
                    if (_transaction.Connection is not null && _connection.State == System.Data.ConnectionState.Open)
                    {
                        await _transaction.RollbackAsync();
                    }
                },
                () => _transactionRolledBack = true,
                exceptions);

            await RunCleanupStepAsync(
                _transactionDisposed,
                () => _transaction.DisposeAsync(),
                () => _transactionDisposed = true,
                exceptions);

            await RunCleanupStepAsync(
                _connectionDisposed,
                () => _connection.DisposeAsync(),
                () => _connectionDisposed = true,
                exceptions);

            if (exceptions.Count == 1)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exceptions[0]).Throw();
            }

            if (exceptions.Count > 1)
            {
                throw new AggregateException(
                    "One or more errors occurred while disposing PostgresTransactionalHarness.",
                    exceptions);
            }
        }

        private static async ValueTask RunCleanupStepAsync(
            bool alreadyCompleted,
            Func<ValueTask> action,
            Action markCompleted,
            List<Exception> exceptions)
        {
            if (alreadyCompleted)
            {
                return;
            }

            try
            {
                await action();
                markCompleted();
            }
            catch (Exception ex)
            {
                exceptions.Add(ex);
            }
        }

        private static ValueTask DisposeQuietlyAsync(IDisposable? disposable)
        {
            if (disposable is null)
            {
                return ValueTask.CompletedTask;
            }

            try
            {
                disposable.Dispose();
            }
            catch
            {
                // Preserve the original initialization exception.
            }

            return ValueTask.CompletedTask;
        }

        private static async ValueTask DisposeAsyncQuietly(IAsyncDisposable? disposable)
        {
            if (disposable is null)
            {
                return;
            }

            try
            {
                await disposable.DisposeAsync();
            }
            catch
            {
                // Preserve the original initialization exception.
            }
        }

        private static async ValueTask RollbackAndDisposeTransactionQuietlyAsync(
            NpgsqlTransaction? transaction,
            NpgsqlConnection? connection)
        {
            if (transaction is null)
            {
                return;
            }

            try
            {
                if (transaction.Connection is not null && connection?.State == System.Data.ConnectionState.Open)
                {
                    await transaction.RollbackAsync();
                }
            }
            catch
            {
                // Preserve the original initialization exception.
            }

            try
            {
                await transaction.DisposeAsync();
            }
            catch
            {
                // Preserve the original initialization exception.
            }
        }
    }
}
