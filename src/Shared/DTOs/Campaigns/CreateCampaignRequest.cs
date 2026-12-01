using System.ComponentModel.DataAnnotations;

namespace Shared.DTOs.Campaigns;

/// <summary>
/// Metadata request DTO for creating a new email campaign.
/// Recipient list CSV is uploaded separately via multipart/form-data stream.
/// </summary>
public sealed class CreateCampaignRequest
{
    [Required(ErrorMessage = "Campaign name is required.")]
    [MaxLength(200, ErrorMessage = "Campaign name must not exceed 200 characters.")]
    public string Name { get; set; } = string.Empty;

    [Required(ErrorMessage = "Email subject is required.")]
    [MaxLength(500, ErrorMessage = "Email subject must not exceed 500 characters.")]
    public string Subject { get; set; } = string.Empty;

    [Required(ErrorMessage = "Email body is required.")]
    public string Body { get; set; } = string.Empty;

    [Required(ErrorMessage = "Sender email is required.")]
    [EmailAddress(ErrorMessage = "Sender email must be a valid email address.")]
    [MaxLength(320, ErrorMessage = "Sender email must not exceed 320 characters.")]
    public string SenderEmail { get; set; } = string.Empty;

    [Required(ErrorMessage = "Sender name is required.")]
    [MaxLength(200, ErrorMessage = "Sender name must not exceed 200 characters.")]
    public string SenderName { get; set; } = string.Empty;
}
