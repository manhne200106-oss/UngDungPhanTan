namespace Campaign.Api.Exceptions;

/// <summary>
/// Thrown when a requested domain resource does not exist. Maps to HTTP 404 Not Found.
/// </summary>
public sealed class ResourceNotFoundException : Exception
{
    public string ErrorCode { get; }

    public ResourceNotFoundException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }
}
