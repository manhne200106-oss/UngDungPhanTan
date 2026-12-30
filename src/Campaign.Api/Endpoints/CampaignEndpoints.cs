using System.ComponentModel.DataAnnotations;
using Campaign.Api.Configuration;
using Campaign.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Shared.Common;
using Shared.DTOs.Campaigns;
using Shared.DTOs.Deliveries;
using Shared.Enums;

namespace Campaign.Api.Endpoints;

/// <summary>
/// Maps Campaign Minimal API endpoints under /api/campaigns.
/// </summary>
public static class CampaignEndpoints
{
    private const int DefaultCampaignPage = 1;
    private const int DefaultCampaignPageSize = 20;
    private const int MaxCampaignPageSize = 100;

    public static IEndpointRouteBuilder MapCampaignEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/campaigns")
            .WithTags("Campaigns");

        group.MapPost("/", CreateCampaignAsync)
            .WithName("CreateCampaign")
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .Produces<CampaignSummaryResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge);

        group.MapGet("/", GetCampaignsAsync)
            .WithName("GetCampaigns")
            .Produces<PagedResult<CampaignSummaryResponse>>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        group.MapGet("/{id:guid}", GetCampaignByIdAsync)
            .WithName("GetCampaignById")
            .Produces<CampaignDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}/deliveries", GetCampaignDeliveriesAsync)
            .WithName("GetCampaignDeliveries")
            .Produces<PagedResult<DeliveryResponse>>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/start", StartCampaignAsync)
            .WithName("StartCampaign")
            .Produces<CampaignSummaryResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/cancel", CancelCampaignAsync)
            .WithName("CancelCampaign")
            .Produces<CampaignSummaryResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/retry-failed", RetryFailedDeliveriesAsync)
            .WithName("RetryFailedDeliveries")
            .Produces<CampaignSummaryResponse>(StatusCodes.Status202Accepted)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }

    private static async Task<IResult> StartCampaignAsync(
        Guid id,
        ICampaignService campaignService,
        CancellationToken cancellationToken)
    {
        var result = await campaignService.StartCampaignAsync(id, cancellationToken);
        return TypedResults.Accepted($"/api/campaigns/{result.Id}", result);
    }

    private static async Task<IResult> CancelCampaignAsync(
        Guid id,
        ICampaignService campaignService,
        CancellationToken cancellationToken)
    {
        var result = await campaignService.CancelCampaignAsync(id, cancellationToken);
        return TypedResults.Ok(result);
    }

    private static async Task<IResult> RetryFailedDeliveriesAsync(
        Guid id,
        RetryCampaignFailedRequest request,
        ICampaignService campaignService,
        CancellationToken cancellationToken)
    {
        var validationErrors = ValidateObject(request);
        if (validationErrors.Count > 0)
        {
            return TypedResults.ValidationProblem(validationErrors);
        }

        var result = await campaignService.RetryFailedDeliveriesAsync(id, request, cancellationToken);
        return TypedResults.Accepted($"/api/campaigns/{result.Id}", result);
    }

    private static async Task<IResult> CreateCampaignAsync(
        HttpContext httpContext,
        ICampaignService campaignService,
        IOptions<CsvUploadOptions> csvUploadOptions,
        CancellationToken cancellationToken)
    {
        if (!httpContext.Request.HasFormContentType)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["contentType"] = ["Request content type must be multipart/form-data."]
            });
        }

        IFormCollection form;
        try
        {
            form = await httpContext.Request.ReadFormAsync(cancellationToken);
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("body length limit", StringComparison.OrdinalIgnoreCase))
        {
            throw new BadHttpRequestException(
                $"Multipart request exceeds the maximum allowed size ({csvUploadOptions.Value.MultipartBodyLengthLimit} bytes).",
                StatusCodes.Status413PayloadTooLarge,
                ex);
        }
        catch (InvalidDataException ex)
        {
            throw new BadHttpRequestException("Invalid multipart/form-data request.", StatusCodes.Status400BadRequest, ex);
        }

        var request = new CreateCampaignRequest
        {
            Name = form["name"].ToString(),
            Subject = form["subject"].ToString(),
            Body = form["body"].ToString(),
            SenderEmail = form["senderEmail"].ToString(),
            SenderName = form["senderName"].ToString()
        };

        var errors = ValidateObject(request);
        var file = form.Files.GetFile("file");

        if (file is null)
        {
            errors["file"] = ["CSV file is required."];
        }
        else if (file.Length == 0)
        {
            errors["file"] = ["CSV file must not be empty."];
        }
        else if (!file.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
        {
            errors["file"] = ["Uploaded file must have a .csv extension."];
        }
        else if (file.Length > csvUploadOptions.Value.MaxFileSizeBytes)
        {
            throw new BadHttpRequestException(
                $"CSV file exceeds the maximum allowed size ({csvUploadOptions.Value.MaxFileSizeBytes} bytes).",
                StatusCodes.Status413PayloadTooLarge);
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await using var csvStream = file!.OpenReadStream();
        var created = await campaignService.CreateCampaignAsync(request, csvStream, cancellationToken);
        return TypedResults.Created($"/api/campaigns/{created.Id}", created);
    }

    private static async Task<IResult> GetCampaignsAsync(
        ICampaignService campaignService,
        CancellationToken cancellationToken,
        [FromQuery] CampaignStatus? status = null,
        [FromQuery, MaxLength(200, ErrorMessage = "Search term must not exceed 200 characters.")] string? search = null,
        [FromQuery, Range(1, int.MaxValue, ErrorMessage = "Page must be at least 1.")] int page = DefaultCampaignPage,
        [FromQuery, Range(1, MaxCampaignPageSize, ErrorMessage = "PageSize must be between 1 and 100.")] int pageSize = DefaultCampaignPageSize)
    {
        var result = await campaignService.GetCampaignsAsync(
            status,
            search,
            page,
            pageSize,
            cancellationToken);

        return TypedResults.Ok(result);
    }

    private static async Task<IResult> GetCampaignByIdAsync(
        Guid id,
        ICampaignService campaignService,
        CancellationToken cancellationToken)
    {
        var result = await campaignService.GetCampaignByIdAsync(id, cancellationToken);
        return TypedResults.Ok(result);
    }

    private static async Task<IResult> GetCampaignDeliveriesAsync(
        Guid id,
        ICampaignService campaignService,
        CancellationToken cancellationToken,
        [FromQuery] DeliveryStatus? status = null,
        [FromQuery] string? search = null,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null)
    {
        var filter = new DeliveryFilterRequest
        {
            Status = status,
            Search = search,
            Page = page ?? DeliveryFilterRequest.DefaultPage,
            PageSize = pageSize ?? DeliveryFilterRequest.DefaultPageSize
        };

        var validationErrors = ValidateObject(filter);
        if (validationErrors.Count > 0)
        {
            return TypedResults.ValidationProblem(validationErrors);
        }

        var result = await campaignService.GetCampaignDeliveriesAsync(id, filter, cancellationToken);
        return TypedResults.Ok(result);
    }

    private static Dictionary<string, string[]> ValidateObject(object instance)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(instance, new ValidationContext(instance), results, validateAllProperties: true);

        var errors = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var result in results)
        {
            var members = result.MemberNames.Any() ? result.MemberNames : new[] { string.Empty };
            var message = result.ErrorMessage ?? "Invalid value.";
            foreach (var member in members)
            {
                if (!errors.TryGetValue(member, out var list))
                {
                    list = [];
                    errors[member] = list;
                }
                list.Add(message);
            }
        }

        return errors.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
    }
}
