namespace Campaign.Api.Exceptions;

/// <summary>
/// Thrown when an operation conflicts with the current campaign state or data constraints.
/// Maps to HTTP 409 Conflict.
/// </summary>
public sealed class CampaignStateConflictException : Exception
{
    public string ErrorCode { get; }

    public CampaignStateConflictException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }
}
