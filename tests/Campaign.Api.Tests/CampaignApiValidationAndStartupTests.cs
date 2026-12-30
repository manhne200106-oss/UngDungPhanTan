using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Campaign.Api.Exceptions;
using Campaign.Api.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Campaign.Api.Tests;

public sealed class CampaignApiValidationAndStartupTests
{
    [Fact]
    public void Startup_ThrowsInvalidOperationException_WhenConnectionStringIsMissing()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ConnectionStrings:DefaultConnection", "");
            });

        var ex = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("ConnectionStrings:DefaultConnection", ex.Message);
    }

    [Theory]
    [InlineData("/api/campaigns?page=0")]
    [InlineData("/api/campaigns?pageSize=0")]
    [InlineData("/api/campaigns?pageSize=101")]
    public async Task GetCampaigns_Returns400ValidationProblemDetails_WhenPaginationIsInvalid(string url)
    {
        using var factory = CreateValidationTestFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(400, doc.RootElement.GetProperty("status").GetInt32());
        Assert.True(doc.RootElement.TryGetProperty("errors", out var errors), $"Body did not contain 'errors': {body}");
        Assert.True(errors.EnumerateObject().Any(), $"Errors object was empty: {body}");
    }

    [Fact]
    public async Task GetCampaigns_Returns400ValidationProblemDetails_WhenSearchExceedsMaxLength()
    {
        using var factory = CreateValidationTestFactory();
        using var client = factory.CreateClient();
        var longSearch = new string('a', 201);

        var response = await client.GetAsync($"/api/campaigns?search={longSearch}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(400, doc.RootElement.GetProperty("status").GetInt32());
        Assert.True(doc.RootElement.TryGetProperty("errors", out var errors), $"Body did not contain 'errors': {body}");
        var searchError = errors.EnumerateObject()
            .FirstOrDefault(p => p.Name.Equals("search", StringComparison.OrdinalIgnoreCase));
        Assert.False(string.IsNullOrEmpty(searchError.Name), $"Expected 'search' key in errors: {body}");
        Assert.True(searchError.Value.GetArrayLength() > 0, $"Expected non-empty error messages for 'search': {body}");
    }

    [Theory]
    [InlineData("/api/campaigns?page=abc")]
    [InlineData("/api/campaigns?status=Invalid")]
    public async Task GetCampaigns_Returns400ProblemDetails_WhenQueryParameterHasInvalidTypeOrEnum(string url)
    {
        using var factory = CreateValidationTestFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(400, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("BAD_REQUEST", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=501")]
    public async Task GetCampaignDeliveries_Returns400ValidationProblemDetails_WhenPaginationIsInvalid(string query)
    {
        using var factory = CreateValidationTestFactory();
        using var client = factory.CreateClient();
        var campaignId = Guid.NewGuid();

        var response = await client.GetAsync($"/api/campaigns/{campaignId}/deliveries?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(400, doc.RootElement.GetProperty("status").GetInt32());
        Assert.True(doc.RootElement.TryGetProperty("errors", out var errors), $"Body did not contain 'errors': {body}");
        Assert.True(errors.EnumerateObject().Any(), $"Errors object was empty: {body}");
    }

    [Fact]
    public async Task GetCampaignDeliveries_Returns400ValidationProblemDetails_WhenSearchExceedsMaxLength()
    {
        using var factory = CreateValidationTestFactory();
        using var client = factory.CreateClient();
        var campaignId = Guid.NewGuid();
        var longSearch = new string('x', 321);

        var response = await client.GetAsync($"/api/campaigns/{campaignId}/deliveries?search={longSearch}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(400, doc.RootElement.GetProperty("status").GetInt32());
        Assert.True(doc.RootElement.TryGetProperty("errors", out var errors), $"Body did not contain 'errors': {body}");
        var searchError = errors.EnumerateObject()
            .FirstOrDefault(p => p.Name.Equals("search", StringComparison.OrdinalIgnoreCase));
        Assert.False(string.IsNullOrEmpty(searchError.Name), $"Expected 'search' key in errors: {body}");
        Assert.True(searchError.Value.GetArrayLength() > 0, $"Expected non-empty error messages for 'search': {body}");
    }

    [Theory]
    [InlineData("page=abc")]
    [InlineData("status=Invalid")]
    public async Task GetCampaignDeliveries_Returns400ProblemDetails_WhenQueryParameterHasInvalidTypeOrEnum(string query)
    {
        using var factory = CreateValidationTestFactory();
        using var client = factory.CreateClient();
        var campaignId = Guid.NewGuid();

        var response = await client.GetAsync($"/api/campaigns/{campaignId}/deliveries?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(400, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("BAD_REQUEST", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task GlobalExceptionHandler_MapsNotFoundConflictTimeoutAndUnexpectedErrorsProperly()
    {
        var capturingService = new CapturingProblemDetailsService();
        var handler = new GlobalExceptionHandler(capturingService, NullLogger<GlobalExceptionHandler>.Instance);

        // 1. 404 ResourceNotFoundException
        var ctx404 = CreateHttpContext("/api/campaigns/123");
        Assert.True(await handler.TryHandleAsync(
            ctx404,
            new ResourceNotFoundException("CAMPAIGN_NOT_FOUND", "Campaign was not found."),
            CancellationToken.None));
        Assert.Equal(StatusCodes.Status404NotFound, ctx404.Response.StatusCode);
        Assert.Equal("CAMPAIGN_NOT_FOUND", capturingService.LastContext!.ProblemDetails.Extensions["errorCode"]);

        // 2. 409 CampaignStateConflictException
        var ctx409 = CreateHttpContext("/api/campaigns/123/start");
        Assert.True(await handler.TryHandleAsync(
            ctx409,
            new CampaignStateConflictException("INVALID_CAMPAIGN_STATE", "Campaign cannot be started."),
            CancellationToken.None));
        Assert.Equal(StatusCodes.Status409Conflict, ctx409.Response.StatusCode);
        Assert.Equal("INVALID_CAMPAIGN_STATE", capturingService.LastContext!.ProblemDetails.Extensions["errorCode"]);

        // 3. 503 TimeoutException
        var ctx503 = CreateHttpContext("/api/campaigns");
        Assert.True(await handler.TryHandleAsync(
            ctx503,
            new TimeoutException("DB timed out"),
            CancellationToken.None));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, ctx503.Response.StatusCode);
        Assert.Equal("DATABASE_UNAVAILABLE", capturingService.LastContext!.ProblemDetails.Extensions["errorCode"]);

        // 4. 500 Unexpected Exception (must NOT leak secret message or stack trace)
        var ctx500 = CreateHttpContext("/api/campaigns");
        Assert.True(await handler.TryHandleAsync(
            ctx500,
            new InvalidOperationException("SECRET_CONNECTION_STRING_LEAK"),
            CancellationToken.None));
        Assert.Equal(StatusCodes.Status500InternalServerError, ctx500.Response.StatusCode);
        Assert.DoesNotContain("SECRET_CONNECTION_STRING_LEAK", capturingService.LastContext!.ProblemDetails.Detail ?? "");
        Assert.True(capturingService.LastContext!.ProblemDetails.Extensions.ContainsKey("traceId"));

        // 5. 499 Client Cancelled
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var ctx499 = CreateHttpContext("/api/campaigns", cts.Token);
        Assert.True(await handler.TryHandleAsync(
            ctx499,
            new OperationCanceledException(cts.Token),
            cts.Token));
        Assert.Equal(StatusCodes.Status499ClientClosedRequest, ctx499.Response.StatusCode);
    }

    [Fact]
    public async Task GlobalExceptionHandler_DoesNotModifyResponseOrWriteBody_WhenResponseHasAlreadyStarted()
    {
        var capturingService = new CapturingProblemDetailsService();
        var handler = new GlobalExceptionHandler(capturingService, NullLogger<GlobalExceptionHandler>.Instance);

        var startedFeature = new StartedHttpResponseFeature { StatusCode = StatusCodes.Status200OK };
        var ctx = new DefaultHttpContext();
        ctx.Features.Set<IHttpResponseFeature>(startedFeature);
        ctx.Request.Method = "GET";
        ctx.Request.Path = "/api/campaigns";

        var handled = await handler.TryHandleAsync(
            ctx,
            new InvalidOperationException("FAILURE_AFTER_RESPONSE_STARTED"),
            CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status200OK, ctx.Response.StatusCode);
        Assert.Null(capturingService.LastContext);

        // Also verify cancellation after response has started does not overwrite status code
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        ctx.RequestAborted = cts.Token;

        var cancelHandled = await handler.TryHandleAsync(
            ctx,
            new OperationCanceledException(cts.Token),
            cts.Token);

        Assert.True(cancelHandled);
        Assert.Equal(StatusCodes.Status200OK, ctx.Response.StatusCode);
        Assert.Null(capturingService.LastContext);
    }

    [Fact]
    public async Task GlobalExceptionHandler_MapsCsvValidationException_To400ValidationProblemDetails()
    {
        var capturingService = new CapturingProblemDetailsService();
        var handler = new GlobalExceptionHandler(capturingService, NullLogger<GlobalExceptionHandler>.Instance);

        var ctx = CreateHttpContext("/api/campaigns");
        ctx.Request.Method = "POST";

        var handled = await handler.TryHandleAsync(
            ctx,
            new CsvValidationException("CSV validation failed.", ["Row 2: Invalid email format.", "Row 3: Duplicate email address."]),
            CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status400BadRequest, ctx.Response.StatusCode);

        var validationProblem = Assert.IsType<HttpValidationProblemDetails>(capturingService.LastContext!.ProblemDetails);
        Assert.Equal(StatusCodes.Status400BadRequest, validationProblem.Status);
        Assert.Equal("CSV_VALIDATION_FAILED", validationProblem.Extensions["errorCode"]);
        Assert.True(validationProblem.Extensions.ContainsKey("traceId"));
        Assert.True(validationProblem.Errors.TryGetValue("csv", out var csvErrors));
        Assert.Equal(2, csvErrors.Length);
    }

    [Fact]
    public void Startup_ThrowsOptionsValidationException_WhenCsvUploadOptionsAreInvalid()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting(
                    "ConnectionStrings:DefaultConnection",
                    "Host=localhost;Port=5432;Database=bulk_notification_dummy;Username=dummy;Password=dummy");
                builder.UseSetting("CsvUpload:MaxFileSizeBytes", "2000");
                builder.UseSetting("CsvUpload:MultipartBodyLengthLimit", "1000");
            });

        Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
    }

    [Fact]
    public async Task CreateCampaign_Returns400ValidationProblemDetails_WhenFileIsMissing()
    {
        using var factory = CreateValidationTestFactory();
        using var client = factory.CreateClient();
        using var form = CreateValidCampaignFormContent();

        var response = await client.PostAsync("/api/campaigns", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(400, doc.RootElement.GetProperty("status").GetInt32());
        Assert.True(doc.RootElement.GetProperty("errors").TryGetProperty("file", out _));
    }

    [Fact]
    public async Task CreateCampaign_Returns400ValidationProblemDetails_WhenFileIsEmptyOrWrongExtension()
    {
        using var factory = CreateValidationTestFactory();
        using var client = factory.CreateClient();

        using var emptyForm = CreateValidCampaignFormContent();
        AddFilePart(emptyForm, "recipients.csv", string.Empty);
        var emptyResponse = await client.PostAsync("/api/campaigns", emptyForm);
        Assert.Equal(HttpStatusCode.BadRequest, emptyResponse.StatusCode);

        using var wrongExtForm = CreateValidCampaignFormContent();
        AddFilePart(wrongExtForm, "recipients.txt", "email\nalice@example.com\n");
        var wrongExtResponse = await client.PostAsync("/api/campaigns", wrongExtForm);
        Assert.Equal(HttpStatusCode.BadRequest, wrongExtResponse.StatusCode);
    }

    [Fact]
    public async Task CreateCampaign_Returns400ValidationProblemDetails_WhenMetadataIsInvalid()
    {
        using var factory = CreateValidationTestFactory();
        using var client = factory.CreateClient();
        using var form = new MultipartFormDataContent
        {
            { new StringContent(""), "name" },
            { new StringContent("Subject"), "subject" },
            { new StringContent("<p>Hi</p>"), "body" },
            { new StringContent("not-an-email"), "senderEmail" },
            { new StringContent("Sender"), "senderName" }
        };
        AddFilePart(form, "recipients.csv", "email\nalice@example.com\n");

        var response = await client.PostAsync("/api/campaigns", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors");
        Assert.Contains(errors.EnumerateObject(), p => p.Name.Equals("name", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors.EnumerateObject(), p => p.Name.Equals("senderEmail", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreateCampaign_Returns413_WhenFileExceedsMaxFileSizeBytes()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting(
                    "ConnectionStrings:DefaultConnection",
                    "Host=localhost;Port=5432;Database=bulk_notification_dummy;Username=dummy;Password=dummy");
                builder.UseSetting("CsvUpload:MaxFileSizeBytes", "20");
                builder.UseSetting("CsvUpload:MultipartBodyLengthLimit", "1048576");
            });
        using var client = factory.CreateClient();
        using var form = CreateValidCampaignFormContent();
        AddFilePart(form, "recipients.csv", "email\nalice@example.com\nbob@example.com\n");

        var response = await client.PostAsync("/api/campaigns", form);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(413, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("PAYLOAD_TOO_LARGE", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task CreateCampaign_Returns413_WhenMultipartExceedsLimit()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting(
                    "ConnectionStrings:DefaultConnection",
                    "Host=localhost;Port=5432;Database=bulk_notification_dummy;Username=dummy;Password=dummy");
                builder.UseSetting("CsvUpload:MaxFileSizeBytes", "50");
                builder.UseSetting("CsvUpload:MultipartBodyLengthLimit", "100");
            });
        using var client = factory.CreateClient();
        using var form = CreateValidCampaignFormContent();
        AddFilePart(form, "recipients.csv", new string('a', 500));

        var response = await client.PostAsync("/api/campaigns", form);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(413, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("PAYLOAD_TOO_LARGE", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task RetryFailed_Returns400ValidationProblemDetails_WhenRetryAllFailedIsTrueAndDeliveryIdsProvided()
    {
        using var factory = CreateValidationTestFactory();
        using var client = factory.CreateClient();
        var content = new StringContent(
            JsonSerializer.Serialize(new { retryAllFailed = true, deliveryIds = new[] { Guid.NewGuid() } }),
            Encoding.UTF8,
            "application/json");

        var response = await client.PostAsync($"/api/campaigns/{Guid.NewGuid()}/retry-failed", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(400, doc.RootElement.GetProperty("status").GetInt32());
        Assert.True(doc.RootElement.TryGetProperty("errors", out _));
    }

    [Fact]
    public async Task RetryFailed_Returns400ValidationProblemDetails_WhenRetryAllFailedIsFalseAndDeliveryIdsEmptyOrNull()
    {
        using var factory = CreateValidationTestFactory();
        using var client = factory.CreateClient();

        using var emptyContent = new StringContent(
            JsonSerializer.Serialize(new { retryAllFailed = false, deliveryIds = Array.Empty<Guid>() }),
            Encoding.UTF8,
            "application/json");
        var emptyResponse = await client.PostAsync($"/api/campaigns/{Guid.NewGuid()}/retry-failed", emptyContent);
        Assert.Equal(HttpStatusCode.BadRequest, emptyResponse.StatusCode);

        using var nullContent = new StringContent(
            "{\"retryAllFailed\":false,\"deliveryIds\":null}",
            Encoding.UTF8,
            "application/json");
        var nullResponse = await client.PostAsync($"/api/campaigns/{Guid.NewGuid()}/retry-failed", nullContent);
        Assert.Equal(HttpStatusCode.BadRequest, nullResponse.StatusCode);
    }

    [Fact]
    public async Task RetryFailed_Returns400ValidationProblemDetails_WhenDeliveryIdsContainsEmptyGuidOrExceedsLimit()
    {
        using var factory = CreateValidationTestFactory();
        using var client = factory.CreateClient();

        using var emptyGuidContent = new StringContent(
            JsonSerializer.Serialize(new { retryAllFailed = false, deliveryIds = new[] { Guid.Empty } }),
            Encoding.UTF8,
            "application/json");
        var emptyGuidResponse = await client.PostAsync($"/api/campaigns/{Guid.NewGuid()}/retry-failed", emptyGuidContent);
        Assert.Equal(HttpStatusCode.BadRequest, emptyGuidResponse.StatusCode);

        var tooMany = Enumerable.Range(0, 1001).Select(_ => Guid.NewGuid()).ToArray();
        using var tooManyContent = new StringContent(
            JsonSerializer.Serialize(new { retryAllFailed = false, deliveryIds = tooMany }),
            Encoding.UTF8,
            "application/json");
        var tooManyResponse = await client.PostAsync($"/api/campaigns/{Guid.NewGuid()}/retry-failed", tooManyContent);
        Assert.Equal(HttpStatusCode.BadRequest, tooManyResponse.StatusCode);
    }

    private static MultipartFormDataContent CreateValidCampaignFormContent()
    {
        return new MultipartFormDataContent
        {
            { new StringContent("Test Campaign"), "name" },
            { new StringContent("Hello Subject"), "subject" },
            { new StringContent("<h1>Hello</h1>"), "body" },
            { new StringContent("noreply@example.com"), "senderEmail" },
            { new StringContent("Bulk System"), "senderName" }
        };
    }

    private static void AddFilePart(MultipartFormDataContent form, string fileName, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(fileContent, "file", fileName);
    }

    private static WebApplicationFactory<Program> CreateValidationTestFactory()
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting(
                    "ConnectionStrings:DefaultConnection",
                    "Host=localhost;Port=5432;Database=bulk_notification_dummy;Username=dummy;Password=dummy");
            });
    }

    private static DefaultHttpContext CreateHttpContext(string path, CancellationToken requestAborted = default)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Path = path;
        context.RequestAborted = requestAborted;
        return context;
    }

    private sealed class StartedHttpResponseFeature : IHttpResponseFeature
    {
        public int StatusCode { get; set; } = StatusCodes.Status200OK;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = Stream.Null;
        public bool HasStarted => true;

        public void OnStarting(Func<object, Task> callback, object state) { }
        public void OnCompleted(Func<object, Task> callback, object state) { }
    }

    private sealed class CapturingProblemDetailsService : IProblemDetailsService
    {
        public ProblemDetailsContext? LastContext { get; private set; }

        public ValueTask WriteAsync(ProblemDetailsContext context)
        {
            LastContext = context;
            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> TryWriteAsync(ProblemDetailsContext context)
        {
            LastContext = context;
            return ValueTask.FromResult(true);
        }
    }
}
