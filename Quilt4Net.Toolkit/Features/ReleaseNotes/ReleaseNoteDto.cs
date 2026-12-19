namespace Quilt4Net.Toolkit.Features.ReleaseNotes;

/// <summary>
/// One application version's release note, as it travels between Quilt4Net.Server and a consumer:
/// what changed in it, an optional summary, and the environments it was released to.
/// The server stores the text verbatim and never renders it, so the consuming app decides how (and
/// whether) to display it.
/// </summary>
public sealed record ReleaseNoteDto
{
    /// <summary>The version this note describes, spelled as it was published (SemVer 2.0).</summary>
    public string Version { get; init; }

    /// <summary>True for a pre-release version. The delta leaves these out unless asked for them.</summary>
    public bool IsPreRelease { get; init; }

    /// <summary>
    /// When the note was last written; republishing a version moves this. For a version that has only
    /// been released and has no note yet, when the version was first recorded.
    /// </summary>
    public DateTime PublishedUtc { get; init; }

    /// <summary>
    /// The note's summary in markdown, or <c>null</c> when the version has only a change list.
    /// Notes published before change lists existed have only this.
    /// </summary>
    public string Markdown { get; init; }

    /// <summary>What changed, in the order the publisher listed it. Empty when the note has only a summary.</summary>
    public IReadOnlyList<ReleaseNoteChangeDto> Changes { get; init; } = [];

    /// <summary>The environments this version was released to, one entry each. Empty when no release has been recorded.</summary>
    public IReadOnlyList<ReleaseNoteReleaseDto> Releases { get; init; } = [];
}
