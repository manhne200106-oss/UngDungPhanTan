using Shared.Enums;

namespace Shared.DTOs.Deliveries;

/// <summary>
/// Response DTO representing an individual recipient delivery status and attempt history.
/// Internal concurrency and lease fields (ClaimVersion, LeaseExpiresAt) are intentionally excluded.
/// </summary>
public sealed record DeliveryResponse
{
    public Guid Id { get; init; }
    public Guid CampaignId { get; init; }
    public string RecipientEmail { get; init; } = string.Empty;
    public string? RecipientName { get; init; }
    public DeliveryStatus Status { get; init; }
    public int AttemptCount { get; init; }
    public int MaxAttempts { get; init; }
    public string? ErrorMessage { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? QueuedAt { get; init; }
    public DateTimeOffset? SentAt { get; init; }
    public DateTimeOffset? LastAttemptAt { get; init; }
    public DateTimeOffset? NextRetryAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}
