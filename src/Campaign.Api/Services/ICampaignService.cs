using Shared.Common;
using Shared.DTOs.Campaigns;
using Shared.DTOs.Deliveries;
using Shared.Enums;

namespace Campaign.Api.Services;

/// <summary>
/// Application service contract for Campaign read and coordination operations.
/// </summary>
public interface ICampaignService
{
    Task<CampaignSummaryResponse> CreateCampaignAsync(
        CreateCampaignRequest request,
        Stream csvStream,
        CancellationToken cancellationToken);

    Task<PagedResult<CampaignSummaryResponse>> GetCampaignsAsync(
        CampaignStatus? status,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    Task<CampaignDetailResponse> GetCampaignByIdAsync(
        Guid id,
        CancellationToken cancellationToken);

    Task<PagedResult<DeliveryResponse>> GetCampaignDeliveriesAsync(
        Guid campaignId,
        DeliveryFilterRequest filter,
        CancellationToken cancellationToken);

    Task<CampaignSummaryResponse> StartCampaignAsync(
        Guid id,
        CancellationToken cancellationToken);

    Task<CampaignSummaryResponse> CancelCampaignAsync(
        Guid id,
        CancellationToken cancellationToken);

    Task<CampaignSummaryResponse> RetryFailedDeliveriesAsync(
        Guid id,
        RetryCampaignFailedRequest request,
        CancellationToken cancellationToken);
}
