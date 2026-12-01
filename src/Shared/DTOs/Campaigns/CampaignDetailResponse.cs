using Shared.Enums;

namespace Shared.DTOs.Campaigns;

/// <summary>
/// Detailed campaign response DTO including static HTML body and full status statistics.
/// </summary>
public sealed record CampaignDetailResponse
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Subject { get; init; } = string.Empty;
    public string Body { get; init; } = string.Empty;
    public string SenderEmail { get; init; } = string.Empty;
    public string SenderName { get; init; } = string.Empty;
    public CampaignStatus Status { get; init; }

    /// <summary>
    /// Percentage of deliveries that reached a terminal state (Sent or Failed), 0.0 to 100.0.
    /// </summary>
    public double ProgressPercentage => Statistics.TotalRecipients <= 0
        ? 0.0
        : Math.Round(((double)(Statistics.SentCount + Statistics.FailedCount) / Statistics.TotalRecipients) * 100.0, 2);

    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public CampaignStatisticsResponse Statistics { get; init; } = new();
}
