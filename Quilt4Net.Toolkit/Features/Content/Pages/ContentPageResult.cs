namespace Quilt4Net.Toolkit.Features.Content.Pages;

/// <summary>A content page, or why there is none.</summary>
public sealed record ContentPageResult
{
    /// <summary>How the read went.</summary>
    public ContentPageStatus Status { get; init; }

    /// <summary>The page. <c>null</c> unless <see cref="Status"/> is <see cref="ContentPageStatus.Found"/>.</summary>
    public ContentPageDto Page { get; init; }
}

/// <summary>How a read of a content page went.</summary>
public enum ContentPageStatus
{
    /// <summary>The server answered that it has no such page.</summary>
    NotFound,

    /// <summary>There is a page.</summary>
    Found,

    /// <summary>
    /// Nobody knows whether the page exists: the server could not be reached, was too slow or answered with an
    /// error, or no api key is configured.
    /// </summary>
    Unavailable,
}
