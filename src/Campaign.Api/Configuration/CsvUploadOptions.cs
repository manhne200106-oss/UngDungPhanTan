using System.ComponentModel.DataAnnotations;

namespace Campaign.Api.Configuration;

/// <summary>
/// Operational limits and timeout settings for CSV recipient uploads.
/// Values are proposed initial defaults and have not yet been load-benchmarked.
/// </summary>
public sealed class CsvUploadOptions : IValidatableObject
{
    public const string SectionName = "CsvUpload";

    /// <summary>
    /// Maximum allowed CSV file size in bytes (default: 10 MB).
    /// </summary>
    [Range(1, long.MaxValue, ErrorMessage = "MaxFileSizeBytes must be greater than 0.")]
    public long MaxFileSizeBytes { get; set; } = 10L * 1024 * 1024;

    /// <summary>
    /// Maximum allowed multipart/form-data body length in bytes (default: 12 MB).
    /// </summary>
    [Range(1, long.MaxValue, ErrorMessage = "MultipartBodyLengthLimit must be greater than 0.")]
    public long MultipartBodyLengthLimit { get; set; } = 12L * 1024 * 1024;

    /// <summary>
    /// Maximum allowed valid recipients per campaign CSV upload (default: 100,000).
    /// </summary>
    [Range(1, int.MaxValue, ErrorMessage = "MaxRecipients must be greater than 0.")]
    public int MaxRecipients { get; set; } = 100_000;

    /// <summary>
    /// Number of Delivery rows persisted per EF Core SaveChangesAsync batch (default: 1,000).
    /// </summary>
    [Range(1, int.MaxValue, ErrorMessage = "InsertBatchSize must be greater than 0.")]
    public int InsertBatchSize { get; set; } = 1_000;

    /// <summary>
    /// Maximum number of row-level validation errors collected before stopping (default: 50).
    /// </summary>
    [Range(1, int.MaxValue, ErrorMessage = "MaxValidationErrors must be greater than 0.")]
    public int MaxValidationErrors { get; set; } = 50;

    /// <summary>
    /// Database command timeout in seconds applied during CSV batch persistence (default: 30).
    /// </summary>
    [Range(1, int.MaxValue, ErrorMessage = "CommandTimeoutSeconds must be greater than 0.")]
    public int CommandTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Overall request processing timeout in seconds for CSV parsing and persistence (default: 120).
    /// </summary>
    [Range(1, int.MaxValue, ErrorMessage = "ProcessingTimeoutSeconds must be greater than 0.")]
    public int ProcessingTimeoutSeconds { get; set; } = 120;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (MultipartBodyLengthLimit < MaxFileSizeBytes)
        {
            yield return new ValidationResult(
                "MultipartBodyLengthLimit must be greater than or equal to MaxFileSizeBytes.",
                [nameof(MultipartBodyLengthLimit), nameof(MaxFileSizeBytes)]);
        }

        if (InsertBatchSize > MaxRecipients)
        {
            yield return new ValidationResult(
                "InsertBatchSize must not exceed MaxRecipients.",
                [nameof(InsertBatchSize), nameof(MaxRecipients)]);
        }
    }
}
