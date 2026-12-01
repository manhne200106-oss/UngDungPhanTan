namespace Shared.Common;

/// <summary>
/// Generic paginated response container with paging metadata.
/// </summary>
public sealed class PagedResult<T>
{
    public IReadOnlyList<T> Items { get; init; } = Array.Empty<T>();
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalCount { get; init; }

    public int TotalPages => PageSize > 0 && TotalCount > 0
        ? (int)Math.Ceiling((double)TotalCount / PageSize)
        : 0;

    public bool HasPreviousPage => Page > 1;
    public bool HasNextPage => Page > 0 && Page < TotalPages;
}
