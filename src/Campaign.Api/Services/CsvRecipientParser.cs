using System.Globalization;
using System.Net.Mail;
using System.Text;
using Campaign.Api.Configuration;
using CsvHelper;
using Microsoft.Extensions.Options;

namespace Campaign.Api.Services;

/// <summary>
/// Streaming CSV recipient parser backed by CsvHelper 34.1.0.
/// Keeps memory bounded by flushing batches of up to InsertBatchSize recipients
/// and capping collected validation errors at MaxValidationErrors.
/// </summary>
public sealed class CsvRecipientParser : ICsvRecipientParser
{
    private const int StreamBufferSize = 64 * 1024;
    private const int MaxEmailLength = 320;
    private const int MaxLocalPartLength = 64;
    private const int MaxDomainLength = 255;
    private const int MaxNameLength = 200;

    private readonly CsvUploadOptions _options;

    public CsvRecipientParser(IOptions<CsvUploadOptions> options)
    {
        _options = options.Value;
    }

    public async Task<CsvParseResult> ParseAsync(
        Stream csvStream,
        Func<IReadOnlyList<ParsedRecipient>, CancellationToken, Task> onBatchAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(csvStream);
        ArgumentNullException.ThrowIfNull(onBatchAsync);

        var maxErrors = _options.MaxValidationErrors;
        var batchSize = _options.InsertBatchSize;
        var maxRecipients = _options.MaxRecipients;

        var errors = new List<string>(Math.Min(maxErrors, 64));
        var seenEmails = new HashSet<string>(StringComparer.Ordinal);
        var batch = new List<ParsedRecipient>(Math.Min(batchSize, 1024));
        var validCount = 0;

        var options = new CsvReaderOptions
        {
            Separator = ',',
            HasHeader = true,
            Mode = CsvMode.Rfc4180,
            AllowLineBreaksInQuotes = true,
            SkipEmptyLines = true,
            TrackLineNumbers = true,
            IncludeValuesInExceptions = false,
            TrimWhitespace = false,
            TrimInsideQuotes = false,
            MalformedData = CsvMalformedDataHandling.Throw,
            FieldCountMismatch = CsvFieldCountHandling.Allow,
            MissingField = CsvMissingFieldHandling.ReturnEmpty,
            ShouldSkipRecord = IsBlankRow,
            Encoding = Encoding.UTF8,
            BufferSize = StreamBufferSize
        };

        using var reader = new StreamReader(
            csvStream,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: StreamBufferSize,
            leaveOpen: true);

        await using var csv = CsvReader.Create(reader, options, leaveOpen: true);

        int emailIndex;
        int nameIndex;
        int expectedFieldCount;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await csv.ReadHeaderAsync(cancellationToken);

            var headerValidation = ValidateHeaders(csv.Headers);
            if (headerValidation.Error is not null)
            {
                return new CsvParseResult(0, [headerValidation.Error]);
            }

            emailIndex = headerValidation.EmailIndex;
            nameIndex = headerValidation.NameIndex;
            expectedFieldCount = headerValidation.ExpectedFieldCount;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (CsvFormatException ex)
        {
            return new CsvParseResult(0, [FormatFatalError(ex.LineNumber, "Malformed CSV header.")]);
        }

        while (errors.Count < maxErrors)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool hasRow;
            try
            {
                hasRow = await csv.ReadAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (CsvFormatException ex)
            {
                batch.Clear();
                AddError(errors, maxErrors, FormatFatalError(ex.LineNumber, "Malformed CSV data."));
                break;
            }

            if (!hasRow)
            {
                break;
            }

            // Use LineNumber (1-based physical line number in CSV, with header on line 1)
            var rowNumber = csv.LineNumber > 0 ? csv.LineNumber : csv.RowNumber;
            var fieldCount = csv.FieldCount;

            if (fieldCount != expectedFieldCount)
            {
                batch.Clear();
                AddError(
                    errors,
                    maxErrors,
                    $"Row {rowNumber}: Expected {expectedFieldCount} field(s), found {fieldCount}.");
                continue;
            }

            var rawEmail = csv.GetString(emailIndex);
            var rawName = nameIndex >= 0 ? csv.GetString(nameIndex) : null;

            var rowHasError = false;

            if (!TryNormalizeAndValidateEmail(rawEmail, out var email, out var emailError))
            {
                batch.Clear();
                AddError(errors, maxErrors, $"Row {rowNumber}: {emailError}");
                rowHasError = true;
            }
            else
            {
                var normalized = email.ToLowerInvariant();
                if (!seenEmails.Add(normalized))
                {
                    batch.Clear();
                    AddError(errors, maxErrors, $"Row {rowNumber}: Duplicate email address.");
                    rowHasError = true;
                }
            }

            string? name = null;
            if (rawName is not null)
            {
                var trimmedName = rawName.Trim();
                if (trimmedName.Length > MaxNameLength)
                {
                    batch.Clear();
                    AddError(errors, maxErrors, $"Row {rowNumber}: Name must not exceed {MaxNameLength} characters.");
                    rowHasError = true;
                }
                else if (trimmedName.Length > 0)
                {
                    name = trimmedName;
                }
            }

            if (rowHasError)
            {
                continue;
            }

            if (validCount >= maxRecipients)
            {
                batch.Clear();
                AddError(errors, maxErrors, $"Row {rowNumber}: Exceeds maximum allowed recipients ({maxRecipients}).");
                break;
            }

            validCount++;

            if (errors.Count == 0)
            {
                batch.Add(new ParsedRecipient(email, name));

                if (batch.Count >= batchSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await onBatchAsync(batch, cancellationToken);
                    batch.Clear();
                }
            }
        }

        if (errors.Count == 0 && batch.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await onBatchAsync(batch, cancellationToken);
            batch.Clear();
        }

        if (errors.Count == 0 && validCount == 0)
        {
            errors.Add("CSV file must contain at least one recipient row.");
        }

        return new CsvParseResult(validCount, errors);
    }

    private static bool IsBlankRow(CsvRow row)
    {
        if (row.FieldCount == 0)
        {
            return true;
        }

        for (var i = 0; i < row.FieldCount; i++)
        {
            if (!string.IsNullOrWhiteSpace(row.GetString(i)))
            {
                return false;
            }
        }

        return true;
    }

    private static (int EmailIndex, int NameIndex, int ExpectedFieldCount, string? Error) ValidateHeaders(
        IReadOnlyList<string> headers)
    {
        if (headers.Count == 0)
        {
            return (-1, -1, 0, "CSV file is empty or missing a header row.");
        }

        var seenHeaders = new HashSet<string>(StringComparer.Ordinal);
        var emailIndex = -1;
        var nameIndex = -1;

        for (var i = 0; i < headers.Count; i++)
        {
            var normalized = (headers[i] ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(normalized))
            {
                return (-1, -1, 0, $"Header column {i + 1} is empty.");
            }

            if (!seenHeaders.Add(normalized))
            {
                return (-1, -1, 0, $"Duplicate column header '{normalized}'.");
            }

            if (normalized == "email")
            {
                emailIndex = i;
            }
            else if (normalized == "name")
            {
                nameIndex = i;
            }
        }

        if (emailIndex < 0)
        {
            return (-1, -1, 0, "Missing required column 'email'.");
        }

        return (emailIndex, nameIndex, headers.Count, null);
    }

    private static bool TryNormalizeAndValidateEmail(
        string rawEmail,
        out string trimmedEmail,
        out string error)
    {
        trimmedEmail = rawEmail.Trim();

        if (trimmedEmail.Length == 0)
        {
            error = "Email address is required.";
            return false;
        }

        if (trimmedEmail.Length > MaxEmailLength)
        {
            error = $"Email address must not exceed {MaxEmailLength} characters.";
            return false;
        }

        for (var i = 0; i < trimmedEmail.Length; i++)
        {
            var ch = trimmedEmail[i];
            if (ch < 0x21 || ch > 0x7E)
            {
                error = "Email address must contain only printable ASCII characters without spaces.";
                return false;
            }

            if (ch == '"')
            {
                error = "Quoted local-part email addresses are not allowed.";
                return false;
            }
        }

        var atIndex = trimmedEmail.IndexOf('@');
        if (atIndex <= 0 || atIndex != trimmedEmail.LastIndexOf('@') || atIndex == trimmedEmail.Length - 1)
        {
            error = "Invalid email format.";
            return false;
        }

        var localPart = trimmedEmail[..atIndex];
        var domain = trimmedEmail[(atIndex + 1)..];

        if (localPart.Length > MaxLocalPartLength || domain.Length > MaxDomainLength)
        {
            error = "Invalid email format.";
            return false;
        }

        if (!domain.Contains('.') ||
            domain.StartsWith('.') ||
            domain.EndsWith('.') ||
            domain.StartsWith('-') ||
            domain.EndsWith('-'))
        {
            error = "Invalid email domain.";
            return false;
        }

        if (!MailAddress.TryCreate(trimmedEmail, out var parsed) ||
            !string.IsNullOrEmpty(parsed.DisplayName) ||
            !string.Equals(parsed.Address, trimmedEmail, StringComparison.Ordinal))
        {
            error = "Invalid email format.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static void AddError(List<string> errors, int maxErrors, string message)
    {
        if (errors.Count < maxErrors)
        {
            errors.Add(message);
        }
    }

    private static string FormatFatalError(long lineNumber, string message)
    {
        return lineNumber > 0 ? $"Row {lineNumber}: {message}" : message;
    }
}
