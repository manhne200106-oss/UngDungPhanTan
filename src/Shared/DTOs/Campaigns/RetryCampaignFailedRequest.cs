using System.ComponentModel.DataAnnotations;

namespace Shared.DTOs.Campaigns;

/// <summary>
/// Explicit request DTO for retrying Failed deliveries of a campaign.
/// Disallows implicit empty-list full retries.
/// </summary>
public sealed class RetryCampaignFailedRequest : IValidatableObject
{
    public const int MaxBatchSize = 1000;

    public bool RetryAllFailed { get; set; }

    public IReadOnlyList<Guid>? DeliveryIds { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (RetryAllFailed)
        {
            if (DeliveryIds is not null)
            {
                yield return new ValidationResult(
                    "DeliveryIds must be null when RetryAllFailed is true.",
                    [nameof(DeliveryIds)]);
            }

            yield break;
        }

        if (DeliveryIds is null || DeliveryIds.Count == 0)
        {
            yield return new ValidationResult(
                "DeliveryIds is required and must contain at least one ID when RetryAllFailed is false.",
                [nameof(DeliveryIds)]);
            yield break;
        }

        if (DeliveryIds.Count > MaxBatchSize)
        {
            yield return new ValidationResult(
                $"DeliveryIds cannot exceed {MaxBatchSize} items per request.",
                [nameof(DeliveryIds)]);
        }

        if (DeliveryIds.Any(id => id == Guid.Empty))
        {
            yield return new ValidationResult(
                "DeliveryIds must not contain empty GUID values.",
                [nameof(DeliveryIds)]);
        }
    }
}
