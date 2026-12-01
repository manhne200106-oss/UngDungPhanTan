using System.ComponentModel.DataAnnotations;
using Shared.Enums;

namespace Shared.DTOs.Deliveries;

/// <summary>
/// Query filter and pagination parameters for listing campaign deliveries.
/// </summary>
public sealed class DeliveryFilterRequest
{
    public const int DefaultPage = 1;
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 500;

    public DeliveryStatus? Status { get; set; }

    [MaxLength(320, ErrorMessage = "Search term must not exceed 320 characters.")]
    public string? Search { get; set; }

    [Range(1, int.MaxValue, ErrorMessage = "Page must be at least 1.")]
    public int Page { get; set; } = DefaultPage;

    [Range(1, MaxPageSize, ErrorMessage = "PageSize must be between 1 and 500.")]
    public int PageSize { get; set; } = DefaultPageSize;
}
