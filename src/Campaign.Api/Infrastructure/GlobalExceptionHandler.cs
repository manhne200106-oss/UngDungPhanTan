using System.Diagnostics;
using Campaign.Api.Exceptions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Campaign.Api.Infrastructure;

/// <summary>
/// Maps unhandled exceptions to consistent RFC 9457 Problem Details responses
/// without leaking sensitive details or stack traces to callers.
/// </summary>
public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private readonly IProblemDetailsService _problemDetailsService;
    private readonly ILogger<GlobalExceptionHandler> _logger;

    public GlobalExceptionHandler(
        IProblemDetailsService problemDetailsService,
        ILogger<GlobalExceptionHandler> logger)
    {
        _problemDetailsService = problemDetailsService;
        _logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (httpContext.Response.HasStarted)
        {
            if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
            {
                _logger.LogDebug(
                    "Request {Method} {Path} was cancelled by the client after the response had started.",
                    httpContext.Request.Method,
                    httpContext.Request.Path);
            }
            else
            {
                _logger.LogWarning(
                    exception,
                    "Unhandled exception for {Method} {Path} after the response had started; skipping ProblemDetails.",
                    httpContext.Request.Method,
                    httpContext.Request.Path);
            }

            return true;
        }

        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            _logger.LogDebug("Request {Method} {Path} was cancelled by the client.",
                httpContext.Request.Method,
                httpContext.Request.Path);

            httpContext.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            return true;
        }

        if (exception is CsvValidationException csvValidation)
        {
            _logger.LogWarning(
                "Request {Method} {Path} failed CSV validation with {ErrorCount} error(s): {Message}",
                httpContext.Request.Method,
                httpContext.Request.Path,
                csvValidation.Errors.Sum(e => e.Value.Length),
                csvValidation.Message);

            httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;

            var validationProblem = new HttpValidationProblemDetails(
                csvValidation.Errors.ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase))
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "One or more validation errors occurred.",
                Detail = csvValidation.Message,
                Instance = httpContext.Request.Path
            };

            validationProblem.Extensions["traceId"] = Activity.Current?.Id ?? httpContext.TraceIdentifier;
            validationProblem.Extensions["errorCode"] = "CSV_VALIDATION_FAILED";

            return await _problemDetailsService.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                Exception = exception,
                ProblemDetails = validationProblem
            });
        }

        var (statusCode, title, detail, errorCode) = MapException(exception);

        if (statusCode >= StatusCodes.Status500InternalServerError)
        {
            _logger.LogError(
                exception,
                "Unhandled server error processing {Method} {Path} (Status {StatusCode}, ErrorCode {ErrorCode}).",
                httpContext.Request.Method,
                httpContext.Request.Path,
                statusCode,
                errorCode);
        }
        else
        {
            _logger.LogWarning(
                "Request {Method} {Path} failed with Status {StatusCode} (ErrorCode {ErrorCode}): {Message}",
                httpContext.Request.Method,
                httpContext.Request.Path,
                statusCode,
                errorCode,
                exception.Message);
        }

        httpContext.Response.StatusCode = statusCode;

        var problemDetails = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = httpContext.Request.Path
        };

        var traceId = Activity.Current?.Id ?? httpContext.TraceIdentifier;
        problemDetails.Extensions["traceId"] = traceId;

        if (!string.IsNullOrWhiteSpace(errorCode))
        {
            problemDetails.Extensions["errorCode"] = errorCode;
        }

        return await _problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = problemDetails
        });
    }

    private static (int StatusCode, string Title, string Detail, string? ErrorCode) MapException(Exception exception)
    {
        return exception switch
        {
            ResourceNotFoundException notFound => (
                StatusCodes.Status404NotFound,
                "Resource not found",
                notFound.Message,
                notFound.ErrorCode),

            CampaignStateConflictException conflict => (
                StatusCodes.Status409Conflict,
                "Campaign state conflict",
                conflict.Message,
                conflict.ErrorCode),

            DbUpdateException dbEx when dbEx.InnerException is PostgresException pgEx
                && pgEx.SqlState == PostgresErrorCodes.UniqueViolation => (
                StatusCodes.Status409Conflict,
                "Resource conflict",
                "The operation conflicts with an existing record.",
                "DUPLICATE_RESOURCE"),

            BadHttpRequestException badRequest => (
                badRequest.StatusCode,
                badRequest.StatusCode == StatusCodes.Status413PayloadTooLarge
                    ? "Payload too large"
                    : "Invalid request",
                badRequest.Message,
                badRequest.StatusCode == StatusCodes.Status413PayloadTooLarge
                    ? "PAYLOAD_TOO_LARGE"
                    : "BAD_REQUEST"),

            NpgsqlException or TimeoutException => (
                StatusCodes.Status503ServiceUnavailable,
                "Database unavailable",
                "The database service is temporarily unavailable. Please try again later.",
                "DATABASE_UNAVAILABLE"),

            _ => (
                StatusCodes.Status500InternalServerError,
                "An unexpected error occurred",
                "An unexpected error occurred while processing the request.",
                "INTERNAL_SERVER_ERROR")
        };
    }
}
