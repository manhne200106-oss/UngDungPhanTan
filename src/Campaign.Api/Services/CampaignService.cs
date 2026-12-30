using Campaign.Api.Configuration;
using Campaign.Api.Exceptions;
using Infrastructure.Data;
using Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Shared.Common;
using Shared.DTOs.Campaigns;
using Shared.DTOs.Deliveries;
using Shared.Enums;
using CampaignEntity = Infrastructure.Entities.Campaign;

namespace Campaign.Api.Services;

/// <summary>
/// Implements Campaign read queries and transactional CSV campaign creation
/// directly over BulkNotificationDbContext without loading full entity graphs into memory.
/// </summary>
public sealed class CampaignService : ICampaignService
{
    private readonly BulkNotificationDbContext _dbContext;
    private readonly ICsvRecipientParser _csvRecipientParser;
    private readonly CsvUploadOptions _csvUploadOptions;

    public CampaignService(
        BulkNotificationDbContext dbContext,
        ICsvRecipientParser csvRecipientParser,
        IOptions<CsvUploadOptions> csvUploadOptions)
    {
        _dbContext = dbContext;
        _csvRecipientParser = csvRecipientParser;
        _csvUploadOptions = csvUploadOptions.Value;
    }

    public async Task<CampaignSummaryResponse> CreateCampaignAsync(
        CreateCampaignRequest request,
        Stream csvStream,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(csvStream);

        var previousCommandTimeout = _dbContext.Database.GetCommandTimeout();
        using var processingCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        processingCts.CancelAfter(TimeSpan.FromSeconds(_csvUploadOptions.ProcessingTimeoutSeconds));
        var processingToken = processingCts.Token;

        IDbContextTransaction? transaction = null;
        var committed = false;

        try
        {
            _dbContext.Database.SetCommandTimeout(_csvUploadOptions.CommandTimeoutSeconds);

            var now = DateTimeOffset.UtcNow;
            var campaign = new CampaignEntity
            {
                Id = Guid.NewGuid(),
                Name = request.Name.Trim(),
                Subject = request.Subject.Trim(),
                Body = request.Body,
                SenderEmail = request.SenderEmail.Trim(),
                SenderName = request.SenderName.Trim(),
                Status = CampaignStatus.Ready,
                TotalRecipients = 0,
                CreatedAt = now
            };

            transaction = await _dbContext.Database.BeginTransactionAsync(processingToken);

            _dbContext.Campaigns.Add(campaign);
            await _dbContext.SaveChangesAsync(processingToken);
            _dbContext.ChangeTracker.Clear();

            var parseResult = await _csvRecipientParser.ParseAsync(
                csvStream,
                async (batch, ct) =>
                {
                    var batchNow = DateTimeOffset.UtcNow;
                    var deliveries = new List<Delivery>(batch.Count);

                    for (var i = 0; i < batch.Count; i++)
                    {
                        var recipient = batch[i];
                        deliveries.Add(new Delivery
                        {
                            Id = Guid.NewGuid(),
                            CampaignId = campaign.Id,
                            RecipientEmail = recipient.Email,
                            RecipientName = recipient.Name,
                            Status = DeliveryStatus.Pending,
                            AttemptCount = 0,
                            MaxAttempts = 3,
                            ClaimVersion = 0,
                            CreatedAt = batchNow,
                            UpdatedAt = batchNow
                        });
                    }

                    _dbContext.Deliveries.AddRange(deliveries);
                    await _dbContext.SaveChangesAsync(ct);
                    _dbContext.ChangeTracker.Clear();
                },
                processingToken);

            if (!parseResult.IsValid)
            {
                await RollbackSafelyAsync(transaction);
                throw new CsvValidationException("CSV validation failed.", parseResult.Errors);
            }

            await _dbContext.Campaigns
                .Where(c => c.Id == campaign.Id)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(c => c.TotalRecipients, parseResult.TotalRecipients),
                    processingToken);

            await transaction.CommitAsync(processingToken);
            committed = true;

            return new CampaignSummaryResponse
            {
                Id = campaign.Id,
                Name = campaign.Name,
                Subject = campaign.Subject,
                SenderEmail = campaign.SenderEmail,
                SenderName = campaign.SenderName,
                Status = CampaignStatus.Ready,
                TotalRecipients = parseResult.TotalRecipients,
                SentCount = 0,
                FailedCount = 0,
                CreatedAt = campaign.CreatedAt,
                StartedAt = campaign.StartedAt,
                CompletedAt = campaign.CompletedAt
            };
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && processingCts.IsCancellationRequested)
        {
            if (transaction is not null && !committed)
            {
                await RollbackSafelyAsync(transaction);
            }

            throw new TimeoutException("CSV processing exceeded the configured timeout.", ex);
        }
        catch
        {
            if (transaction is not null && !committed)
            {
                await RollbackSafelyAsync(transaction);
            }

            throw;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }

            _dbContext.ChangeTracker.Clear();
            _dbContext.Database.SetCommandTimeout(previousCommandTimeout);
        }
    }

    private static async Task RollbackSafelyAsync(IDbContextTransaction transaction)
    {
        try
        {
            // Use CancellationToken.None so rollback still runs even after client cancellation or processing timeout.
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch
        {
            // Preserve the original failure exception; disposal will clean up the connection state.
        }
    }

    public async Task<PagedResult<CampaignSummaryResponse>> GetCampaignsAsync(
        CampaignStatus? status,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = _dbContext.Campaigns.AsNoTracking();

        if (status.HasValue)
        {
            query = query.Where(c => c.Status == status.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{EscapeLikePattern(search.Trim())}%";
            query = query.Where(c =>
                EF.Functions.ILike(c.Name, pattern, "\\") ||
                EF.Functions.ILike(c.Subject, pattern, "\\"));
        }

        var totalCount = await query.CountAsync(cancellationToken);

        if (totalCount == 0)
        {
            return new PagedResult<CampaignSummaryResponse>
            {
                Items = Array.Empty<CampaignSummaryResponse>(),
                Page = page,
                PageSize = pageSize,
                TotalCount = 0
            };
        }

        var campaigns = await query
            .OrderByDescending(c => c.CreatedAt)
            .ThenBy(c => c.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.Subject,
                c.SenderEmail,
                c.SenderName,
                c.Status,
                c.TotalRecipients,
                c.CreatedAt,
                c.StartedAt,
                c.CompletedAt
            })
            .ToListAsync(cancellationToken);

        if (campaigns.Count == 0)
        {
            return new PagedResult<CampaignSummaryResponse>
            {
                Items = Array.Empty<CampaignSummaryResponse>(),
                Page = page,
                PageSize = pageSize,
                TotalCount = totalCount
            };
        }

        var campaignIds = campaigns.Select(c => c.Id).ToList();

        var terminalCounts = await _dbContext.Deliveries
            .AsNoTracking()
            .Where(d => campaignIds.Contains(d.CampaignId) &&
                        (d.Status == DeliveryStatus.Sent || d.Status == DeliveryStatus.Failed))
            .GroupBy(d => new { d.CampaignId, d.Status })
            .Select(g => new { g.Key.CampaignId, g.Key.Status, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var countLookup = terminalCounts.ToDictionary(
            x => (x.CampaignId, x.Status),
            x => x.Count);

        var items = campaigns.Select(c => new CampaignSummaryResponse
        {
            Id = c.Id,
            Name = c.Name,
            Subject = c.Subject,
            SenderEmail = c.SenderEmail,
            SenderName = c.SenderName,
            Status = c.Status,
            TotalRecipients = c.TotalRecipients,
            SentCount = countLookup.GetValueOrDefault((c.Id, DeliveryStatus.Sent)),
            FailedCount = countLookup.GetValueOrDefault((c.Id, DeliveryStatus.Failed)),
            CreatedAt = c.CreatedAt,
            StartedAt = c.StartedAt,
            CompletedAt = c.CompletedAt
        }).ToList();

        return new PagedResult<CampaignSummaryResponse>
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalCount = totalCount
        };
    }

    public async Task<CampaignDetailResponse> GetCampaignByIdAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var campaign = await _dbContext.Campaigns
            .AsNoTracking()
            .Where(c => c.Id == id)
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.Subject,
                c.Body,
                c.SenderEmail,
                c.SenderName,
                c.Status,
                c.TotalRecipients,
                c.CreatedAt,
                c.StartedAt,
                c.CompletedAt
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (campaign is null)
        {
            throw new ResourceNotFoundException("CAMPAIGN_NOT_FOUND", $"Campaign '{id}' was not found.");
        }

        var statusCounts = await _dbContext.Deliveries
            .AsNoTracking()
            .Where(d => d.CampaignId == id)
            .GroupBy(d => d.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var counts = statusCounts.ToDictionary(x => x.Status, x => x.Count);

        var statistics = new CampaignStatisticsResponse
        {
            CampaignId = campaign.Id,
            TotalRecipients = campaign.TotalRecipients,
            PendingCount = counts.GetValueOrDefault(DeliveryStatus.Pending),
            QueuedCount = counts.GetValueOrDefault(DeliveryStatus.Queued),
            SendingCount = counts.GetValueOrDefault(DeliveryStatus.Sending),
            RetryingCount = counts.GetValueOrDefault(DeliveryStatus.Retrying),
            SentCount = counts.GetValueOrDefault(DeliveryStatus.Sent),
            FailedCount = counts.GetValueOrDefault(DeliveryStatus.Failed)
        };

        return new CampaignDetailResponse
        {
            Id = campaign.Id,
            Name = campaign.Name,
            Subject = campaign.Subject,
            Body = campaign.Body,
            SenderEmail = campaign.SenderEmail,
            SenderName = campaign.SenderName,
            Status = campaign.Status,
            CreatedAt = campaign.CreatedAt,
            StartedAt = campaign.StartedAt,
            CompletedAt = campaign.CompletedAt,
            Statistics = statistics
        };
    }

    public async Task<PagedResult<DeliveryResponse>> GetCampaignDeliveriesAsync(
        Guid campaignId,
        DeliveryFilterRequest filter,
        CancellationToken cancellationToken)
    {
        var campaignExists = await _dbContext.Campaigns
            .AsNoTracking()
            .AnyAsync(c => c.Id == campaignId, cancellationToken);

        if (!campaignExists)
        {
            throw new ResourceNotFoundException("CAMPAIGN_NOT_FOUND", $"Campaign '{campaignId}' was not found.");
        }

        var query = _dbContext.Deliveries
            .AsNoTracking()
            .Where(d => d.CampaignId == campaignId);

        if (filter.Status.HasValue)
        {
            query = query.Where(d => d.Status == filter.Status.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = $"%{EscapeLikePattern(filter.Search.Trim())}%";
            query = query.Where(d =>
                EF.Functions.ILike(d.RecipientEmail, pattern, "\\") ||
                (d.RecipientName != null && EF.Functions.ILike(d.RecipientName, pattern, "\\")));
        }

        var totalCount = await query.CountAsync(cancellationToken);

        if (totalCount == 0)
        {
            return new PagedResult<DeliveryResponse>
            {
                Items = Array.Empty<DeliveryResponse>(),
                Page = filter.Page,
                PageSize = filter.PageSize,
                TotalCount = 0
            };
        }

        var items = await query
            .OrderBy(d => d.CreatedAt)
            .ThenBy(d => d.Id)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .Select(d => new DeliveryResponse
            {
                Id = d.Id,
                CampaignId = d.CampaignId,
                RecipientEmail = d.RecipientEmail,
                RecipientName = d.RecipientName,
                Status = d.Status,
                AttemptCount = d.AttemptCount,
                MaxAttempts = d.MaxAttempts,
                ErrorMessage = d.ErrorMessage,
                CreatedAt = d.CreatedAt,
                QueuedAt = d.QueuedAt,
                SentAt = d.SentAt,
                LastAttemptAt = d.LastAttemptAt,
                NextRetryAt = d.NextRetryAt,
                UpdatedAt = d.UpdatedAt
            })
            .ToListAsync(cancellationToken);

        return new PagedResult<DeliveryResponse>
        {
            Items = items,
            Page = filter.Page,
            PageSize = filter.PageSize,
            TotalCount = totalCount
        };
    }

    public async Task<CampaignSummaryResponse> StartCampaignAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var updated = await _dbContext.Campaigns
            .Where(c => c.Id == id && c.Status == CampaignStatus.Ready)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(c => c.Status, CampaignStatus.Enqueuing)
                    .SetProperty(c => c.StartedAt, now),
                cancellationToken);

        if (updated == 0)
        {
            var currentStatus = await _dbContext.Campaigns
                .AsNoTracking()
                .Where(c => c.Id == id)
                .Select(c => (CampaignStatus?)c.Status)
                .FirstOrDefaultAsync(cancellationToken);

            if (currentStatus is null)
            {
                throw new ResourceNotFoundException("CAMPAIGN_NOT_FOUND", $"Campaign '{id}' was not found.");
            }

            throw new CampaignStateConflictException(
                "INVALID_CAMPAIGN_STATE",
                $"Campaign '{id}' cannot be started from status '{currentStatus.Value}'.");
        }

        var summary = await BuildCampaignSummaryAsync(id, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return summary;
    }

    public async Task<CampaignSummaryResponse> CancelCampaignAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var updated = await _dbContext.Campaigns
            .Where(c => c.Id == id &&
                (c.Status == CampaignStatus.Draft ||
                 c.Status == CampaignStatus.Ready ||
                 c.Status == CampaignStatus.Enqueuing ||
                 c.Status == CampaignStatus.Processing))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(c => c.Status, CampaignStatus.Cancelled)
                    .SetProperty(c => c.CompletedAt, now),
                cancellationToken);

        if (updated == 0)
        {
            var currentStatus = await _dbContext.Campaigns
                .AsNoTracking()
                .Where(c => c.Id == id)
                .Select(c => (CampaignStatus?)c.Status)
                .FirstOrDefaultAsync(cancellationToken);

            if (currentStatus is null)
            {
                throw new ResourceNotFoundException("CAMPAIGN_NOT_FOUND", $"Campaign '{id}' was not found.");
            }

            if (currentStatus.Value == CampaignStatus.Completed)
            {
                throw new CampaignStateConflictException(
                    "CAMPAIGN_ALREADY_COMPLETED",
                    $"Campaign '{id}' is already completed and cannot be cancelled.");
            }

            // Already Cancelled: idempotent 200 OK preserving original CompletedAt.
        }

        var summary = await BuildCampaignSummaryAsync(id, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return summary;
    }

    public async Task<CampaignSummaryResponse> RetryFailedDeliveriesAsync(
        Guid id,
        RetryCampaignFailedRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

        var lockedCampaign = await _dbContext.Campaigns
            .FromSqlInterpolated($"SELECT * FROM campaigns WHERE id = {id} FOR UPDATE")
            .AsNoTracking()
            .Select(c => new { c.Id, c.Status })
            .FirstOrDefaultAsync(cancellationToken);

        if (lockedCampaign is null)
        {
            throw new ResourceNotFoundException("CAMPAIGN_NOT_FOUND", $"Campaign '{id}' was not found.");
        }

        if (lockedCampaign.Status == CampaignStatus.Cancelled)
        {
            throw new CampaignStateConflictException(
                "CAMPAIGN_CANCELLED",
                $"Campaign '{id}' is cancelled and cannot retry failed deliveries.");
        }

        if (lockedCampaign.Status is CampaignStatus.Draft or CampaignStatus.Ready)
        {
            throw new CampaignStateConflictException(
                "INVALID_CAMPAIGN_STATE",
                $"Campaign '{id}' cannot retry failed deliveries from status '{lockedCampaign.Status}'.");
        }

        var deliveriesQuery = _dbContext.Deliveries
            .Where(d => d.CampaignId == id && d.Status == DeliveryStatus.Failed);

        if (!request.RetryAllFailed)
        {
            var distinctIds = request.DeliveryIds!.Distinct().ToArray();
            deliveriesQuery = deliveriesQuery.Where(d => distinctIds.Contains(d.Id));
        }

        var now = DateTimeOffset.UtcNow;
        var retriedCount = await deliveriesQuery.ExecuteUpdateAsync(
            setters => setters
                .SetProperty(d => d.Status, DeliveryStatus.Pending)
                .SetProperty(d => d.MaxAttempts, d => d.AttemptCount + 1)
                .SetProperty(d => d.ClaimVersion, d => d.ClaimVersion + 1)
                .SetProperty(d => d.NextRetryAt, (DateTimeOffset?)null)
                .SetProperty(d => d.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(d => d.ErrorMessage, (string?)null)
                .SetProperty(d => d.UpdatedAt, now),
            cancellationToken);

        if (retriedCount > 0 &&
            (lockedCampaign.Status == CampaignStatus.Processing || lockedCampaign.Status == CampaignStatus.Completed))
        {
            await _dbContext.Campaigns
                .Where(c => c.Id == id)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(c => c.Status, CampaignStatus.Enqueuing)
                        .SetProperty(c => c.CompletedAt, (DateTimeOffset?)null),
                    cancellationToken);
        }

        var summary = await BuildCampaignSummaryAsync(id, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return summary;
    }

    private async Task<CampaignSummaryResponse> BuildCampaignSummaryAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var campaign = await _dbContext.Campaigns
            .AsNoTracking()
            .Where(c => c.Id == id)
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.Subject,
                c.SenderEmail,
                c.SenderName,
                c.Status,
                c.TotalRecipients,
                c.CreatedAt,
                c.StartedAt,
                c.CompletedAt
            })
            .FirstAsync(cancellationToken);

        var terminalCounts = await _dbContext.Deliveries
            .AsNoTracking()
            .Where(d => d.CampaignId == id &&
                        (d.Status == DeliveryStatus.Sent || d.Status == DeliveryStatus.Failed))
            .GroupBy(d => d.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var counts = terminalCounts.ToDictionary(x => x.Status, x => x.Count);

        return new CampaignSummaryResponse
        {
            Id = campaign.Id,
            Name = campaign.Name,
            Subject = campaign.Subject,
            SenderEmail = campaign.SenderEmail,
            SenderName = campaign.SenderName,
            Status = campaign.Status,
            TotalRecipients = campaign.TotalRecipients,
            SentCount = counts.GetValueOrDefault(DeliveryStatus.Sent),
            FailedCount = counts.GetValueOrDefault(DeliveryStatus.Failed),
            CreatedAt = campaign.CreatedAt,
            StartedAt = campaign.StartedAt,
            CompletedAt = campaign.CompletedAt
        };
    }

    private static string EscapeLikePattern(string input)
    {
        return input
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
    }
}
