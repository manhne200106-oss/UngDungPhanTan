using Shared.Enums;

namespace Shared.DTOs.Campaigns;

/// <summary>
/// Summary response DTO for displaying campaigns in list views without full HTML body.
/// </summary>
public sealed record CampaignSummaryResponse
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Subject { get; init; } = string.Empty;
    public string SenderEmail { get; init; } = string.Empty;
    public string SenderName { get; init; } = string.Empty;
    public CampaignStatus Status { get; init; }
    public int TotalRecipients { get; init; }
    public int SentCount { get; init; }
    public int FailedCount { get; init; }

    /// <summary>
    /// Deliveries not yet in a terminal state (Pending + Queued + Sending + Retrying).
    /// </summary>
    public int RemainingCount => Math.Max(0, TotalRecipients - (SentCount + FailedCount));

    /// <summary>
    /// Percentage of deliveries that reached a terminal state (Sent or Failed), 0.0 to 100.0.
    /// </summary>
    public double ProgressPercentage => TotalRecipients <= 0
        ? 0.0
        : Math.Round(((double)(SentCount + FailedCount) / TotalRecipients) * 100.0, 2);

    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
}
