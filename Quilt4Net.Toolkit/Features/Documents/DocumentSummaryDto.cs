namespace Quilt4Net.Toolkit.Features.Documents;

/// <summary>One document of an application, with its latest published version.</summary>
public sealed record DocumentSummaryDto
{
    /// <summary>The application the document belongs to.</summary>
    public string Application { get; init; }

    /// <summary>The document's name, such as <c>toc</c> or <c>dpa</c>.</summary>
    public string Name { get; init; }

    /// <summary>The latest published version, or <c>null</c> when the document has only drafts or scheduled versions.</summary>
    public string LatestVersion { get; init; }

    /// <summary>When <see cref="LatestVersion"/> was published, or <c>null</c>.</summary>
    public DateTime? LatestPublishedUtc { get; init; }

    /// <summary>The languages <see cref="LatestVersion"/> is written in.</summary>
    public IReadOnlyList<DocumentLanguageDto> Languages { get; init; } = [];
}
