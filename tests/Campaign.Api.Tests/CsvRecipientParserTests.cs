using System.Text;
using Campaign.Api.Configuration;
using Campaign.Api.Services;
using Microsoft.Extensions.Options;

namespace Campaign.Api.Tests;

public sealed class CsvRecipientParserTests
{
    private static CsvRecipientParser CreateParser(Action<CsvUploadOptions>? configure = null)
    {
        var options = new CsvUploadOptions();
        configure?.Invoke(options);
        return new CsvRecipientParser(Options.Create(options));
    }

    private static MemoryStream ToUtf8Stream(string content, bool includeBom = false)
    {
        var preamble = includeBom ? Encoding.UTF8.GetPreamble() : [];
        var bytes = Encoding.UTF8.GetBytes(content);
        var combined = new byte[preamble.Length + bytes.Length];
        Buffer.BlockCopy(preamble, 0, combined, 0, preamble.Length);
        Buffer.BlockCopy(bytes, 0, combined, preamble.Length, bytes.Length);
        return new MemoryStream(combined);
    }

    [Fact]
    public async Task ParseAsync_ValidCsvWithEmailAndName_ReturnsAllRecipientsInOrder()
    {
        const string csv = """
            email,name
            alice@example.com,Alice
            bob@example.com,Bob Smith
            """;

        var parser = CreateParser();
        var collected = new List<ParsedRecipient>();
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (batch, _) =>
        {
            collected.AddRange(batch);
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
        Assert.Equal(2, result.TotalRecipients);
        Assert.Equal(
            [
                new ParsedRecipient("alice@example.com", "Alice"),
                new ParsedRecipient("bob@example.com", "Bob Smith")
            ],
            collected);
    }

    [Fact]
    public async Task ParseAsync_EmailOnlyCsv_SetsRecipientNameToNull()
    {
        const string csv = """
            email
            alice@example.com
            bob@example.com
            """;

        var parser = CreateParser();
        var collected = new List<ParsedRecipient>();
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (batch, _) =>
        {
            collected.AddRange(batch);
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.True(result.IsValid);
        Assert.Equal(2, result.TotalRecipients);
        Assert.All(collected, r => Assert.Null(r.Name));
    }

    [Fact]
    public async Task ParseAsync_Utf8BomAndTrimmedCaseInsensitiveHeaders_Succeeds()
    {
        const string csv = " EMAIL , Name \nalice@example.com,Alice\n";

        var parser = CreateParser();
        var collected = new List<ParsedRecipient>();
        using var stream = ToUtf8Stream(csv, includeBom: true);

        var result = await parser.ParseAsync(stream, (batch, _) =>
        {
            collected.AddRange(batch);
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.True(result.IsValid);
        Assert.Single(collected);
        Assert.Equal("alice@example.com", collected[0].Email);
        Assert.Equal("Alice", collected[0].Name);
    }

    [Fact]
    public async Task ParseAsync_QuotedFieldsWithCommaAndNewline_ParsesCorrectly()
    {
        const string csv = "email,name\nalice@example.com,\"Smith, John\"\nbob@example.com,\"Line1\nLine2\"\n";

        var parser = CreateParser();
        var collected = new List<ParsedRecipient>();
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (batch, _) =>
        {
            collected.AddRange(batch);
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.True(result.IsValid);
        Assert.Equal(2, collected.Count);
        Assert.Equal("Smith, John", collected[0].Name);
        Assert.Equal("Line1\nLine2", collected[1].Name);
    }

    [Fact]
    public async Task ParseAsync_BlankLinesAndWhitespaceOnlyName_SkipsBlanksAndSetsEmptyNameToNull()
    {
        const string csv = "email,name\n\n  ,  \nalice@example.com,   \n\nbob@example.com,Bob\n   \n";

        var parser = CreateParser();
        var collected = new List<ParsedRecipient>();
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (batch, _) =>
        {
            collected.AddRange(batch);
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.True(result.IsValid);
        Assert.Equal(2, collected.Count);
        Assert.Null(collected[0].Name);
        Assert.Equal("Bob", collected[1].Name);
    }

    [Theory]
    [InlineData("email,Email,name\nalice@example.com,a@b.com,Alice\n", "Duplicate column header")]
    [InlineData("email,name,NAME\nalice@example.com,Alice,A\n", "Duplicate column header")]
    [InlineData("name,phone\nAlice,123\n", "Missing required column 'email'")]
    [InlineData("", "empty or missing a header")]
    public async Task ParseAsync_InvalidHeader_StopsImmediatelyWithError(string csv, string expectedSubstring)
    {
        var parser = CreateParser();
        var batchCalls = 0;
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (_, _) =>
        {
            batchCalls++;
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Equal(0, batchCalls);
        Assert.Single(result.Errors);
        Assert.Contains(expectedSubstring, result.Errors[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ParseAsync_HeaderOnlyCsv_ReturnsError()
    {
        const string csv = "email,name\n\n";
        var parser = CreateParser();
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (_, _) => Task.CompletedTask, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Equal(0, result.TotalRecipients);
        Assert.Single(result.Errors);
        Assert.Contains("at least one recipient", result.Errors[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ParseAsync_EmailWithSurroundingWhitespace_IsTrimmedBeforeSaving()
    {
        const string csv = "email,name\n\"  Alice@Example.com  \",  Alice  \n";
        var parser = CreateParser();
        var collected = new List<ParsedRecipient>();
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (batch, _) =>
        {
            collected.AddRange(batch);
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.True(result.IsValid);
        Assert.Single(collected);
        Assert.Equal("Alice@Example.com", collected[0].Email);
        Assert.Equal("Alice", collected[0].Name);
    }

    [Fact]
    public async Task ParseAsync_DuplicateEmailCaseInsensitive_RejectsEntireFile()
    {
        const string csv = "email,name\nTest@Example.com,First\ntest@example.com,Second\n";
        var parser = CreateParser();
        var batchCalls = 0;
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (_, _) =>
        {
            batchCalls++;
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Equal(0, batchCalls);
        Assert.Single(result.Errors);
        Assert.Contains("Row 3", result.Errors[0]);
        Assert.Contains("Duplicate", result.Errors[0], StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("\"John Doe <john@example.com>\"")]
    [InlineData("\"\"\"john.doe\"\"@example.com\"")]
    [InlineData("tést@example.com")]
    [InlineData("user@localhost")]
    [InlineData("user@.example.com")]
    [InlineData("user@example.com.")]
    [InlineData("user@-example.com")]
    [InlineData("user@example.com-")]
    [InlineData("not-an-email")]
    [InlineData("user name@example.com")]
    public async Task ParseAsync_InvalidEmailFormats_AreRejected(string rawEmail)
    {
        var csv = $"email,name\n{rawEmail},Alice\n";
        var parser = CreateParser();
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (_, _) => Task.CompletedTask, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Single(result.Errors);
        Assert.Contains("Row 2", result.Errors[0]);
    }

    [Fact]
    public async Task ParseAsync_NameTooLong_IsRejected()
    {
        var longName = new string('N', 201);
        var csv = $"email,name\nalice@example.com,{longName}\n";
        var parser = CreateParser();
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (_, _) => Task.CompletedTask, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Single(result.Errors);
        Assert.Contains("Row 2", result.Errors[0]);
        Assert.Contains("200", result.Errors[0]);
    }

    [Fact]
    public async Task ParseAsync_MissingAndExtraFields_ContinueCollectingAllRecoverableErrors()
    {
        const string csv = """
            email,name
            alice@example.com
            bob@example.com,Bob,ExtraValue
            invalid-email,Charlie
            """;

        var parser = CreateParser();
        var batchCalls = 0;
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (_, _) =>
        {
            batchCalls++;
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Equal(0, batchCalls);
        Assert.Equal(3, result.Errors.Count);
        Assert.Contains("Row 2", result.Errors[0]);
        Assert.Contains("Expected 2 field(s), found 1", result.Errors[0]);
        Assert.Contains("Row 3", result.Errors[1]);
        Assert.Contains("Expected 2 field(s), found 3", result.Errors[1]);
        Assert.Contains("Row 4", result.Errors[2]);
    }

    [Fact]
    public async Task ParseAsync_RecoverableErrors_StopFlushingNewBatchesAndCapAt50()
    {
        var sb = new StringBuilder();
        sb.AppendLine("email,name");
        sb.AppendLine("valid1@example.com,Valid1");
        for (var i = 1; i <= 60; i++)
        {
            sb.AppendLine($"invalid-{i},User{i}");
        }

        var parser = CreateParser(o => o.InsertBatchSize = 1);
        var batchCalls = 0;
        using var stream = ToUtf8Stream(sb.ToString());

        var result = await parser.ParseAsync(stream, (_, _) =>
        {
            batchCalls++;
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.False(result.IsValid);
        // Only the valid row BEFORE the first error could have flushed.
        Assert.Equal(1, batchCalls);
        Assert.Equal(50, result.Errors.Count);
    }

    [Fact]
    public async Task ParseAsync_BadDataFound_StopsImmediatelyWithoutReadingSubsequentRows()
    {
        // Row 2 contains malformed quoting (characters after closing quote), triggering BadDataFound.
        // Row 3 is also invalid and must NOT be reported if parser stops immediately.
        const string csv = "email,name\nalice@example.com,\"bad\"quote\ninvalid-row-3,Charlie\n";
        var parser = CreateParser();
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (_, _) => Task.CompletedTask, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Single(result.Errors);
        Assert.Contains("Row 2", result.Errors[0]);
        Assert.Contains("Malformed CSV data", result.Errors[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ParseAsync_UnclosedQuote_StopsImmediatelyWithMalformedError()
    {
        const string csv = "email,name\nalice@example.com,\"unclosed name\ninvalid-row-3,Charlie\n";
        var parser = CreateParser();
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (_, _) => Task.CompletedTask, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Single(result.Errors);
        Assert.Contains("Malformed CSV", result.Errors[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ParseAsync_FlushesInBatchesOf1000AndStopsWhenExceeding100000()
    {
        var sb = new StringBuilder(capacity: 3_500_000);
        sb.AppendLine("email");
        for (var i = 0; i < 100_001; i++)
        {
            sb.Append("u").Append(i).Append("@e.co\n");
        }

        var parser = CreateParser();
        var batchSizes = new List<int>();
        using var stream = ToUtf8Stream(sb.ToString());

        var result = await parser.ParseAsync(stream, (batch, _) =>
        {
            batchSizes.Add(batch.Count);
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Equal(100, batchSizes.Count);
        Assert.All(batchSizes, s => Assert.Equal(1000, s));
        Assert.Single(result.Errors);
        Assert.Contains("100000", result.Errors[0]);
    }

    [Fact]
    public async Task ParseAsync_WhenCancellationRequested_ThrowsOperationCanceledException()
    {
        const string csv = "email,name\nalice@example.com,Alice\nbob@example.com,Bob\n";
        var parser = CreateParser();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var stream = ToUtf8Stream(csv);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            parser.ParseAsync(stream, (_, _) => Task.CompletedTask, cts.Token));
    }

    [Fact]
    public async Task ParseAsync_DuplicateInSecondBatch_StopsFurtherFlushesAndRejectsFile()
    {
        const string csv = """
            email,name
            a@example.com,A
            b@example.com,B
            A@EXAMPLE.COM,DupOfA
            c@example.com,C
            """;

        var parser = CreateParser(o => o.InsertBatchSize = 2);
        var batchSizes = new List<int>();
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (batch, _) =>
        {
            batchSizes.Add(batch.Count);
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Single(batchSizes);
        Assert.Equal(2, batchSizes[0]);
        Assert.Single(result.Errors);
        Assert.Contains("Row 4", result.Errors[0]);
        Assert.Contains("Duplicate", result.Errors[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ParseAsync_InvalidEmailInSecondBatch_StopsFurtherFlushesAndRejectsFile()
    {
        const string csv = """
            email,name
            a@example.com,A
            b@example.com,B
            not-an-email,Bad
            c@example.com,C
            """;

        var parser = CreateParser(o => o.InsertBatchSize = 2);
        var batchSizes = new List<int>();
        using var stream = ToUtf8Stream(csv);

        var result = await parser.ParseAsync(stream, (batch, _) =>
        {
            batchSizes.Add(batch.Count);
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Single(batchSizes);
        Assert.Equal(2, batchSizes[0]);
        Assert.Single(result.Errors);
        Assert.Contains("Row 4", result.Errors[0]);
    }

    [Fact]
    public async Task ParseAsync_WhenCancelledInsideBatchCallback_PropagatesOperationCanceledException()
    {
        const string csv = """
            email,name
            a@example.com,A
            b@example.com,B
            c@example.com,C
            d@example.com,D
            """;

        var parser = CreateParser(o => o.InsertBatchSize = 2);
        using var cts = new CancellationTokenSource();
        var batchCount = 0;
        using var stream = ToUtf8Stream(csv);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            parser.ParseAsync(stream, (_, ct) =>
            {
                batchCount++;
                cts.Cancel();
                ct.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }, cts.Token));

        Assert.Equal(1, batchCount);
    }
}
