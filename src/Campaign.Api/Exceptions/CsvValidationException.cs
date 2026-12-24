namespace Campaign.Api.Exceptions;

/// <summary>
/// Thrown when an uploaded CSV file or its records fail validation.
/// Maps to HTTP 400 Bad Request with RFC 9457 ValidationProblemDetails.
/// </summary>
public sealed class CsvValidationException : Exception
{
    public IReadOnlyDictionary<string, string[]> Errors { get; }

    public CsvValidationException(
        string message,
        IReadOnlyDictionary<string, string[]> errors)
        : base(message)
    {
        Errors = errors;
    }

    public CsvValidationException(string message, IEnumerable<string> csvErrors)
        : this(
            message,
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["csv"] = csvErrors.ToArray()
            })
    {
    }
}
