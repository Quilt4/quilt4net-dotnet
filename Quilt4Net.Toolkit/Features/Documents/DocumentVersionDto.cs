namespace Quilt4Net.Toolkit.Features.Documents;

/// <summary>One version of a document, with the languages it is written in and each text's checksums.</summary>
public sealed record DocumentVersionDto
{
    /// <summary>The version, as it was published: free text such as <c>3</c>, <c>2026-01</c> or <c>v2.1</c>.</summary>
    public string Version { get; init; }

    /// <summary>Where the version stands. Reads list only <see cref="DocumentStatus.Published"/> versions.</summary>
    public DocumentStatus Status { get; init; }

    /// <summary>When the version is, or was, published; <c>null</c> for a draft.</summary>
    public DateTime? PublishedUtc { get; init; }

    /// <summary>The version's texts, one per language.</summary>
    public IReadOnlyList<DocumentTextInfoDto> Texts { get; init; } = [];
}
