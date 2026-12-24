namespace Campaign.Api.Services;

/// <summary>
/// Represents a validated and normalized recipient parsed from a CSV row.
/// </summary>
public sealed record ParsedRecipient(string Email, string? Name);

/// <summary>
/// Summarizes the outcome of streaming CSV recipient parsing.
/// </summary>
public sealed record CsvParseResult(int TotalRecipients, IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0 && TotalRecipients > 0;
}

/// <summary>
/// Streams recipient rows from a CSV stream, validates headers and records,
/// and invokes <c>onBatchAsync</c> with bounded batches of valid recipients.
/// </summary>
/// <remarks>
/// Batches are emitted speculatively once <c>InsertBatchSize</c> valid rows are read,
/// before subsequent rows are validated. Callers MUST execute persistence inside a
/// rollback-capable PostgreSQL transaction and roll back whenever <c>!result.IsValid</c>.
/// </remarks>
public interface ICsvRecipientParser
{
    Task<CsvParseResult> ParseAsync(
        Stream csvStream,
        Func<IReadOnlyList<ParsedRecipient>, CancellationToken, Task> onBatchAsync,
        CancellationToken cancellationToken);
}
