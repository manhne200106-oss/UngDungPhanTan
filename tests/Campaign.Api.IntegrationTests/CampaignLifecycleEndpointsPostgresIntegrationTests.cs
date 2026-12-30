using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Infrastructure.Data;
using Infrastructure.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Shared.DTOs.Campaigns;
using Shared.Enums;
using CampaignEntity = Infrastructure.Entities.Campaign;

namespace Campaign.Api.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class CampaignLifecycleEndpointsPostgresIntegrationTests
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task StartCampaign_WhenReady_TransitionsToEnqueuingSetsStartedAtAndLeavesDeliveriesUnchanged()
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignId = Guid.NewGuid();
        var deliveryId = Guid.NewGuid();

        await SeedCampaignAsync(connectionString, campaignId, CampaignStatus.Ready,
            CreateDelivery(deliveryId, campaignId, "a@example.com", DeliveryStatus.Pending));

        await using var factory = CreateFactory(connectionString);
        using var client = factory.CreateClient();

        try
        {
            var response = await client.PostAsync($"/api/campaigns/{campaignId}/start", content: null);

            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var summary = await response.Content.ReadFromJsonAsync<CampaignSummaryResponse>(WebJsonOptions);
            Assert.NotNull(summary);
            Assert.Equal(CampaignStatus.Enqueuing, summary.Status);
            Assert.NotNull(summary.StartedAt);

            await using var db = CreateDbContext(connectionString);
            var dbCampaign = await db.Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaignId);
            Assert.Equal(CampaignStatus.Enqueuing, dbCampaign.Status);
            Assert.NotNull(dbCampaign.StartedAt);

            var dbDelivery = await db.Deliveries.AsNoTracking().SingleAsync(d => d.Id == deliveryId);
            Assert.Equal(DeliveryStatus.Pending, dbDelivery.Status);
        }
        finally
        {
            await CleanupCampaignAsync(connectionString, campaignId);
        }
    }

    [Fact]
    public async Task StartCampaign_WhenNotFound_Returns404()
    {
        var connectionString = GetRequiredTestConnectionString();
        await using var factory = CreateFactory(connectionString);
        using var client = factory.CreateClient();

        var response = await client.PostAsync($"/api/campaigns/{Guid.NewGuid()}/start", content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await AssertErrorCodeAsync(response, "CAMPAIGN_NOT_FOUND");
    }

    [Theory]
    [InlineData(CampaignStatus.Draft)]
    [InlineData(CampaignStatus.Enqueuing)]
    [InlineData(CampaignStatus.Processing)]
    [InlineData(CampaignStatus.Completed)]
    [InlineData(CampaignStatus.Cancelled)]
    public async Task StartCampaign_WhenInvalidState_Returns409(CampaignStatus initialStatus)
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignId = Guid.NewGuid();
        await SeedCampaignAsync(connectionString, campaignId, initialStatus);

        await using var factory = CreateFactory(connectionString);
        using var client = factory.CreateClient();

        try
        {
            var response = await client.PostAsync($"/api/campaigns/{campaignId}/start", content: null);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            await AssertErrorCodeAsync(response, "INVALID_CAMPAIGN_STATE");
        }
        finally
        {
            await CleanupCampaignAsync(connectionString, campaignId);
        }
    }

    [Fact]
    public async Task StartCampaign_ConcurrentRequests_ExactlyOne202AndOne409()
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignId = Guid.NewGuid();
        await SeedCampaignAsync(connectionString, campaignId, CampaignStatus.Ready);

        await using var factory = CreateFactory(connectionString);
        using var client1 = factory.CreateClient();
        using var client2 = factory.CreateClient();

        try
        {
            var t1 = client1.PostAsync($"/api/campaigns/{campaignId}/start", content: null);
            var t2 = client2.PostAsync($"/api/campaigns/{campaignId}/start", content: null);
            var responses = await Task.WhenAll(t1, t2);

            var statusCodes = responses.Select(r => r.StatusCode).OrderBy(s => s).ToArray();
            Assert.Equal([HttpStatusCode.Accepted, HttpStatusCode.Conflict], statusCodes);
        }
        finally
        {
            await CleanupCampaignAsync(connectionString, campaignId);
        }
    }

    [Theory]
    [InlineData(CampaignStatus.Draft)]
    [InlineData(CampaignStatus.Ready)]
    [InlineData(CampaignStatus.Enqueuing)]
    [InlineData(CampaignStatus.Processing)]
    public async Task CancelCampaign_WhenActiveOrDraft_TransitionsToCancelledAndLeavesDeliveriesUnchanged(CampaignStatus initialStatus)
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignId = Guid.NewGuid();
        var dPending = CreateDelivery(Guid.NewGuid(), campaignId, "p@example.com", DeliveryStatus.Pending);
        var dQueued = CreateDelivery(Guid.NewGuid(), campaignId, "q@example.com", DeliveryStatus.Queued);
        var dSending = CreateDelivery(Guid.NewGuid(), campaignId, "s@example.com", DeliveryStatus.Sending);
        var dRetrying = CreateDelivery(Guid.NewGuid(), campaignId, "r@example.com", DeliveryStatus.Retrying);
        var dSent = CreateDelivery(Guid.NewGuid(), campaignId, "ok@example.com", DeliveryStatus.Sent);
        var dFailed = CreateDelivery(Guid.NewGuid(), campaignId, "f@example.com", DeliveryStatus.Failed);

        await SeedCampaignAsync(connectionString, campaignId, initialStatus, dPending, dQueued, dSending, dRetrying, dSent, dFailed);

        await using var factory = CreateFactory(connectionString);
        using var client = factory.CreateClient();

        try
        {
            var response = await client.PostAsync($"/api/campaigns/{campaignId}/cancel", content: null);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var summary = await response.Content.ReadFromJsonAsync<CampaignSummaryResponse>(WebJsonOptions);
            Assert.NotNull(summary);
            Assert.Equal(CampaignStatus.Cancelled, summary.Status);
            Assert.NotNull(summary.CompletedAt);

            var firstCompletedAt = summary.CompletedAt.Value;

            // Repeated cancel must be idempotent 200 OK preserving original CompletedAt
            var repeatResponse = await client.PostAsync($"/api/campaigns/{campaignId}/cancel", content: null);
            Assert.Equal(HttpStatusCode.OK, repeatResponse.StatusCode);
            var repeatSummary = await repeatResponse.Content.ReadFromJsonAsync<CampaignSummaryResponse>(WebJsonOptions);
            Assert.NotNull(repeatSummary);
            Assert.Equal(CampaignStatus.Cancelled, repeatSummary.Status);
            Assert.Equal(firstCompletedAt, repeatSummary.CompletedAt);

            // Verify no delivery statuses were modified
            await using var db = CreateDbContext(connectionString);
            var statuses = await db.Deliveries.AsNoTracking()
                .Where(d => d.CampaignId == campaignId)
                .ToDictionaryAsync(d => d.Id, d => d.Status);

            Assert.Equal(DeliveryStatus.Pending, statuses[dPending.Id]);
            Assert.Equal(DeliveryStatus.Queued, statuses[dQueued.Id]);
            Assert.Equal(DeliveryStatus.Sending, statuses[dSending.Id]);
            Assert.Equal(DeliveryStatus.Retrying, statuses[dRetrying.Id]);
            Assert.Equal(DeliveryStatus.Sent, statuses[dSent.Id]);
            Assert.Equal(DeliveryStatus.Failed, statuses[dFailed.Id]);
        }
        finally
        {
            await CleanupCampaignAsync(connectionString, campaignId);
        }
    }

    [Fact]
    public async Task CancelCampaign_WhenCompleted_Returns409AndWhenMissing_Returns404()
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignId = Guid.NewGuid();
        await SeedCampaignAsync(connectionString, campaignId, CampaignStatus.Completed);

        await using var factory = CreateFactory(connectionString);
        using var client = factory.CreateClient();

        try
        {
            var conflictResponse = await client.PostAsync($"/api/campaigns/{campaignId}/cancel", content: null);
            Assert.Equal(HttpStatusCode.Conflict, conflictResponse.StatusCode);
            await AssertErrorCodeAsync(conflictResponse, "CAMPAIGN_ALREADY_COMPLETED");

            var notFoundResponse = await client.PostAsync($"/api/campaigns/{Guid.NewGuid()}/cancel", content: null);
            Assert.Equal(HttpStatusCode.NotFound, notFoundResponse.StatusCode);
            await AssertErrorCodeAsync(notFoundResponse, "CAMPAIGN_NOT_FOUND");
        }
        finally
        {
            await CleanupCampaignAsync(connectionString, campaignId);
        }
    }

    [Fact]
    public async Task RetryFailed_RetryAll_UpdatesOnlyFailedPreservesAttemptCountAndTransitionsCompletedToEnqueuing()
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignId = Guid.NewGuid();

        var dFailed = CreateDelivery(Guid.NewGuid(), campaignId, "f@example.com", DeliveryStatus.Failed);
        dFailed.AttemptCount = 1;
        dFailed.MaxAttempts = 3;
        dFailed.ClaimVersion = 2;
        dFailed.ErrorMessage = "550 permanent";
        dFailed.NextRetryAt = DateTimeOffset.UtcNow.AddMinutes(5);
        dFailed.LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(2);

        var dSending = CreateDelivery(Guid.NewGuid(), campaignId, "s@example.com", DeliveryStatus.Sending);
        var dRetrying = CreateDelivery(Guid.NewGuid(), campaignId, "r@example.com", DeliveryStatus.Retrying);
        var dSent = CreateDelivery(Guid.NewGuid(), campaignId, "ok@example.com", DeliveryStatus.Sent);

        await SeedCampaignAsync(connectionString, campaignId, CampaignStatus.Completed, dFailed, dSending, dRetrying, dSent);

        await using var factory = CreateFactory(connectionString);
        using var client = factory.CreateClient();

        try
        {
            var response = await client.PostAsJsonAsync(
                $"/api/campaigns/{campaignId}/retry-failed",
                new RetryCampaignFailedRequest { RetryAllFailed = true });

            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var summary = await response.Content.ReadFromJsonAsync<CampaignSummaryResponse>(WebJsonOptions);
            Assert.NotNull(summary);
            Assert.Equal(CampaignStatus.Enqueuing, summary.Status);
            Assert.Null(summary.CompletedAt);

            await using var db = CreateDbContext(connectionString);
            var updatedFailed = await db.Deliveries.AsNoTracking().SingleAsync(d => d.Id == dFailed.Id);
            Assert.Equal(DeliveryStatus.Pending, updatedFailed.Status);
            Assert.Equal(1, updatedFailed.AttemptCount);
            Assert.Equal(2, updatedFailed.MaxAttempts); // AttemptCount + 1, NOT GREATEST(3, 2)
            Assert.Equal(3, updatedFailed.ClaimVersion);
            Assert.Null(updatedFailed.ErrorMessage);
            Assert.Null(updatedFailed.NextRetryAt);
            Assert.Null(updatedFailed.LeaseExpiresAt);

            Assert.Equal(DeliveryStatus.Sending, (await db.Deliveries.AsNoTracking().SingleAsync(d => d.Id == dSending.Id)).Status);
            Assert.Equal(DeliveryStatus.Retrying, (await db.Deliveries.AsNoTracking().SingleAsync(d => d.Id == dRetrying.Id)).Status);
            Assert.Equal(DeliveryStatus.Sent, (await db.Deliveries.AsNoTracking().SingleAsync(d => d.Id == dSent.Id)).Status);
        }
        finally
        {
            await CleanupCampaignAsync(connectionString, campaignId);
        }
    }

    [Fact]
    public async Task RetryFailed_SelectedIds_IgnoresDuplicateNonexistentAndForeignIds()
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignId = Guid.NewGuid();
        var foreignCampaignId = Guid.NewGuid();

        var dTarget = CreateDelivery(Guid.NewGuid(), campaignId, "t@example.com", DeliveryStatus.Failed);
        var dUntouched = CreateDelivery(Guid.NewGuid(), campaignId, "u@example.com", DeliveryStatus.Failed);
        var dForeign = CreateDelivery(Guid.NewGuid(), foreignCampaignId, "x@example.com", DeliveryStatus.Failed);

        await SeedCampaignAsync(connectionString, campaignId, CampaignStatus.Processing, dTarget, dUntouched);
        await SeedCampaignAsync(connectionString, foreignCampaignId, CampaignStatus.Processing, dForeign);

        await using var factory = CreateFactory(connectionString);
        using var client = factory.CreateClient();

        try
        {
            var response = await client.PostAsJsonAsync(
                $"/api/campaigns/{campaignId}/retry-failed",
                new RetryCampaignFailedRequest
                {
                    RetryAllFailed = false,
                    DeliveryIds = [dTarget.Id, dTarget.Id, Guid.NewGuid(), dForeign.Id]
                });

            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

            await using var db = CreateDbContext(connectionString);
            Assert.Equal(DeliveryStatus.Pending, (await db.Deliveries.AsNoTracking().SingleAsync(d => d.Id == dTarget.Id)).Status);
            Assert.Equal(DeliveryStatus.Failed, (await db.Deliveries.AsNoTracking().SingleAsync(d => d.Id == dUntouched.Id)).Status);
            Assert.Equal(DeliveryStatus.Failed, (await db.Deliveries.AsNoTracking().SingleAsync(d => d.Id == dForeign.Id)).Status);
        }
        finally
        {
            await CleanupCampaignAsync(connectionString, campaignId);
            await CleanupCampaignAsync(connectionString, foreignCampaignId);
        }
    }

    [Fact]
    public async Task RetryFailed_WhenZeroMatch_Returns202AndKeepsCampaignStatus()
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignId = Guid.NewGuid();
        var dSent = CreateDelivery(Guid.NewGuid(), campaignId, "ok@example.com", DeliveryStatus.Sent);
        await SeedCampaignAsync(connectionString, campaignId, CampaignStatus.Completed, dSent);

        await using var factory = CreateFactory(connectionString);
        using var client = factory.CreateClient();

        try
        {
            var response = await client.PostAsJsonAsync(
                $"/api/campaigns/{campaignId}/retry-failed",
                new RetryCampaignFailedRequest { RetryAllFailed = true });

            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var summary = await response.Content.ReadFromJsonAsync<CampaignSummaryResponse>(WebJsonOptions);
            Assert.NotNull(summary);
            Assert.Equal(CampaignStatus.Completed, summary.Status);
        }
        finally
        {
            await CleanupCampaignAsync(connectionString, campaignId);
        }
    }

    [Theory]
    [InlineData(CampaignStatus.Cancelled, "CAMPAIGN_CANCELLED")]
    [InlineData(CampaignStatus.Draft, "INVALID_CAMPAIGN_STATE")]
    [InlineData(CampaignStatus.Ready, "INVALID_CAMPAIGN_STATE")]
    public async Task RetryFailed_WhenInvalidCampaignState_Returns409(CampaignStatus status, string expectedErrorCode)
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignId = Guid.NewGuid();
        await SeedCampaignAsync(connectionString, campaignId, status);

        await using var factory = CreateFactory(connectionString);
        using var client = factory.CreateClient();

        try
        {
            var response = await client.PostAsJsonAsync(
                $"/api/campaigns/{campaignId}/retry-failed",
                new RetryCampaignFailedRequest { RetryAllFailed = true });

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            await AssertErrorCodeAsync(response, expectedErrorCode);
        }
        finally
        {
            await CleanupCampaignAsync(connectionString, campaignId);
        }
    }

    [Fact]
    public async Task RetryFailed_ConcurrentWithCancel_DoesNotLeaveInconsistentState()
    {
        var connectionString = GetRequiredTestConnectionString();
        var campaignId = Guid.NewGuid();
        var dFailed = CreateDelivery(Guid.NewGuid(), campaignId, "f@example.com", DeliveryStatus.Failed);
        await SeedCampaignAsync(connectionString, campaignId, CampaignStatus.Processing, dFailed);

        await using var factory = CreateFactory(connectionString);
        using var client1 = factory.CreateClient();
        using var client2 = factory.CreateClient();

        try
        {
            var cancelTask = client1.PostAsync($"/api/campaigns/{campaignId}/cancel", content: null);
            var retryTask = client2.PostAsJsonAsync(
                $"/api/campaigns/{campaignId}/retry-failed",
                new RetryCampaignFailedRequest { RetryAllFailed = true });

            var responses = await Task.WhenAll(cancelTask, retryTask);
            Assert.Equal(HttpStatusCode.OK, responses[0].StatusCode);
            Assert.Contains(responses[1].StatusCode, new[] { HttpStatusCode.Accepted, HttpStatusCode.Conflict });

            await using var db = CreateDbContext(connectionString);
            var finalCampaign = await db.Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaignId);
            Assert.Equal(CampaignStatus.Cancelled, finalCampaign.Status);
        }
        finally
        {
            await CleanupCampaignAsync(connectionString, campaignId);
        }
    }

    private static string GetRequiredTestConnectionString()
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__TestConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Missing required environment variable 'ConnectionStrings__TestConnection'. " +
                "Configure a dedicated PostgreSQL test database and set 'ConnectionStrings__TestConnection' before running integration tests.");
        }

        return connectionString;
    }

    private static WebApplicationFactory<Program> CreateFactory(string connectionString)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
            });
    }

    private static BulkNotificationDbContext CreateDbContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<BulkNotificationDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        return new BulkNotificationDbContext(options);
    }

    private static async Task SeedCampaignAsync(
        string connectionString,
        Guid campaignId,
        CampaignStatus status,
        params Delivery[] deliveries)
    {
        await using var db = CreateDbContext(connectionString);
        var now = DateTimeOffset.UtcNow;
        db.Campaigns.Add(new CampaignEntity
        {
            Id = campaignId,
            Name = $"P4.4-{campaignId:N}",
            Subject = "Subject",
            Body = "<p>Body</p>",
            SenderEmail = "noreply@example.com",
            SenderName = "System",
            Status = status,
            TotalRecipients = deliveries.Length,
            CreatedAt = now,
            CompletedAt = status is CampaignStatus.Completed or CampaignStatus.Cancelled ? now : null
        });

        if (deliveries.Length > 0)
        {
            db.Deliveries.AddRange(deliveries);
        }

        await db.SaveChangesAsync();
    }

    private static Delivery CreateDelivery(Guid id, Guid campaignId, string email, DeliveryStatus status)
    {
        var now = DateTimeOffset.UtcNow;
        return new Delivery
        {
            Id = id,
            CampaignId = campaignId,
            RecipientEmail = email,
            Status = status,
            AttemptCount = status is DeliveryStatus.Sent or DeliveryStatus.Failed ? 1 : 0,
            MaxAttempts = 3,
            ClaimVersion = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    private static async Task CleanupCampaignAsync(string connectionString, Guid campaignId)
    {
        await using var db = CreateDbContext(connectionString);
        await db.Deliveries.Where(d => d.CampaignId == campaignId).ExecuteDeleteAsync();
        await db.Campaigns.Where(c => c.Id == campaignId).ExecuteDeleteAsync();
    }

    private static async Task AssertErrorCodeAsync(HttpResponseMessage response, string expectedErrorCode)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(expectedErrorCode, doc.RootElement.GetProperty("errorCode").GetString());
    }
}
