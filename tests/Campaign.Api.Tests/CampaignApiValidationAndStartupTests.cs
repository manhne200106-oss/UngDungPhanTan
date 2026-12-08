using System.Net;
using System.Text.Json;
using Campaign.Api.Exceptions;
using Campaign.Api.Infrastructure;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
