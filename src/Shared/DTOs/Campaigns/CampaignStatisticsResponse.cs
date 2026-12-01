namespace Shared.DTOs.Campaigns;

/// <summary>
/// Detailed delivery status breakdown for a single campaign.
/// Each count maps strictly to one DeliveryStatus value; their sum equals TotalRecipients.
/// </summary>
public sealed record CampaignStatisticsResponse
{
    public Guid CampaignId { get; init; }
    public int TotalRecipients { get; init; }
    public int PendingCount { get; init; }
    public int QueuedCount { get; init; }
    public int SendingCount { get; init; }
    public int RetryingCount { get; init; }
    public int SentCount { get; init; }
    public int FailedCount { get; init; }

    /// <summary>
    /// Percentage of Sent deliveries relative to TotalRecipients, 0.0 to 100.0.
    /// </summary>
    public double SuccessRate => TotalRecipients <= 0
        ? 0.0
        : Math.Round(((double)SentCount / TotalRecipients) * 100.0, 2);
}
