using System.ComponentModel.DataAnnotations;
using Campaign.Api.Services;
using Microsoft.AspNetCore.Mvc;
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

        return endpoints;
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
