namespace Shared.Contracts;

/// <summary>
/// RabbitMQ message contract instructing a worker to attempt processing a specific delivery.
/// Excludes recipient PII and campaign HTML content; the worker loads authoritative data
/// directly from PostgreSQL during atomic claim.
/// </summary>
public sealed record SendEmailNotificationCommand
{
    /// <summary>
    /// Unique identifier of this RabbitMQ message instance for tracing and diagnostics.
    /// Distinct from DeliveryId and not used for database concurrency control.
    /// </summary>
    public Guid MessageId { get; init; } = Guid.NewGuid();

    /// <summary>
    /// Identifier of the target Delivery record in PostgreSQL.
    /// </summary>
    public Guid DeliveryId { get; init; }

    /// <summary>
    /// Identifier of the parent Campaign record in PostgreSQL.
    /// </summary>
    public Guid CampaignId { get; init; }

    /// <summary>
    /// Fencing token expected on the Delivery record when the worker performs atomic claim.
    /// </summary>
    public int ExpectedClaimVersion { get; init; }

    /// <summary>
    /// UTC timestamp when the command was enqueued into RabbitMQ.
    /// </summary>
    public DateTimeOffset EnqueuedAt { get; init; } = DateTimeOffset.UtcNow;
}
