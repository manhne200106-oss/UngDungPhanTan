using Campaign.Api.Configuration;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Contracts;
using Shared.Enums;

namespace Campaign.Api.Services;

public sealed class CampaignEnqueuerHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IRabbitMqPublisher _publisher;
    private readonly EnqueuerOptions _options;
    private readonly ILogger<CampaignEnqueuerHostedService> _logger;

    public CampaignEnqueuerHostedService(
        IServiceScopeFactory scopeFactory,
        IRabbitMqPublisher publisher,
        IOptions<EnqueuerOptions> options,
        ILogger<CampaignEnqueuerHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _publisher = publisher;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("CampaignEnqueuerHostedService is disabled by configuration.");
            return;
        }

        _logger.LogInformation(
            "CampaignEnqueuerHostedService started (batchSize={BatchSize}, pollIntervalMs={PollIntervalMs}, errorBackoffMs={ErrorBackoffMs}).",
            _options.BatchSize,
            _options.PollIntervalMs,
            _options.ErrorBackoffMs);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var publishedCount = await ProcessEnqueuingCycleAsync(stoppingToken);
                if (publishedCount == 0)
                {
                    await Task.Delay(_options.PollIntervalMs, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Unexpected error in CampaignEnqueuerHostedService cycle. Backing off for {ErrorBackoffMs}ms.",
                    _options.ErrorBackoffMs);

                try
                {
                    await Task.Delay(_options.ErrorBackoffMs, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        _logger.LogInformation("CampaignEnqueuerHostedService stopped gracefully.");
    }

    public async Task<int> ProcessEnqueuingCycleAsync(CancellationToken cancellationToken)
    {
        List<Guid> enqueuingCampaignIds;

        await using (var scope = _scopeFactory.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<BulkNotificationDbContext>();
            dbContext.Database.SetCommandTimeout(TimeSpan.FromSeconds(_options.CommandTimeoutSeconds));

            enqueuingCampaignIds = await dbContext.Campaigns
                .AsNoTracking()
                .Where(c => c.Status == CampaignStatus.Enqueuing)
                .OrderBy(c => c.StartedAt)
                .ThenBy(c => c.Id)
                .Select(c => c.Id)
                .ToListAsync(cancellationToken);
        }

        if (enqueuingCampaignIds.Count == 0)
        {
            return 0;
        }

        var totalPublished = 0;

        foreach (var campaignId in enqueuingCampaignIds)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                totalPublished += await EnqueueCampaignBatchAsync(campaignId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to enqueue batch for campaign {CampaignId}. Continuing with remaining campaigns.",
                    campaignId);
            }
        }

        return totalPublished;
    }

    private async Task<int> EnqueueCampaignBatchAsync(Guid campaignId, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BulkNotificationDbContext>();
        dbContext.Database.SetCommandTimeout(TimeSpan.FromSeconds(_options.CommandTimeoutSeconds));

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var pendingDeliveries = await dbContext.Database
                .SqlQuery<PendingDeliveryRow>($"""
                    SELECT d.id AS "Id", d.campaign_id AS "CampaignId", d.claim_version AS "ClaimVersion"
                    FROM deliveries d
                    INNER JOIN campaigns c ON d.campaign_id = c.id
                    WHERE d.campaign_id = {campaignId}
                      AND d.status = {(int)DeliveryStatus.Pending}
                      AND c.status = {(int)CampaignStatus.Enqueuing}
                    ORDER BY d.id
                    LIMIT {_options.BatchSize}
                    FOR UPDATE OF d SKIP LOCKED
                    """)
                .ToListAsync(cancellationToken);

            if (pendingDeliveries.Count == 0)
            {
                var transitioned = await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE campaigns
                    SET status = {(int)CampaignStatus.Processing}
                    WHERE id = {campaignId}
                      AND status = {(int)CampaignStatus.Enqueuing}
                      AND NOT EXISTS (
                          SELECT 1
                          FROM deliveries
                          WHERE campaign_id = {campaignId}
                            AND status = {(int)DeliveryStatus.Pending}
                      )
                    """, cancellationToken);

                await transaction.CommitAsync(cancellationToken);

                if (transitioned > 0)
                {
                    _logger.LogInformation(
                        "Campaign {CampaignId} transitioned from Enqueuing to Processing (no Pending deliveries remain).",
                        campaignId);
                }

                return 0;
            }

            var enqueuedAt = DateTimeOffset.UtcNow;

            foreach (var row in pendingDeliveries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var command = new SendEmailNotificationCommand
                {
                    MessageId = Guid.NewGuid(),
                    DeliveryId = row.Id,
                    CampaignId = row.CampaignId,
                    ExpectedClaimVersion = row.ClaimVersion,
                    EnqueuedAt = enqueuedAt
                };

                await _publisher.PublishAsync(command, cancellationToken);
            }

            var deliveryIds = pendingDeliveries.Select(d => d.Id).ToArray();
            var now = DateTimeOffset.UtcNow;

            var updatedCount = await dbContext.Deliveries
                .Where(d => deliveryIds.Contains(d.Id) && d.Status == DeliveryStatus.Pending)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(d => d.Status, DeliveryStatus.Queued)
                    .SetProperty(d => d.QueuedAt, now)
                    .SetProperty(d => d.UpdatedAt, now),
                    cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            _logger.LogInformation(
                "Enqueued {PublishedCount} notification commands for campaign {CampaignId} ({UpdatedCount} deliveries updated to Queued).",
                pendingDeliveries.Count,
                campaignId,
                updatedCount);

            return pendingDeliveries.Count;
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch (Exception rollbackEx)
            {
                _logger.LogWarning(
                    rollbackEx,
                    "Failed to rollback transaction for campaign {CampaignId} after enqueue error.",
                    campaignId);
            }

            throw;
        }
    }

    private sealed class PendingDeliveryRow
    {
        public Guid Id { get; init; }
        public Guid CampaignId { get; init; }
        public int ClaimVersion { get; init; }
    }
}
