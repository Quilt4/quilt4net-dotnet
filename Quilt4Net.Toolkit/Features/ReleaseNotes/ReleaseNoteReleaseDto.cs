namespace Quilt4Net.Toolkit.Features.ReleaseNotes;

/// <summary>
/// One environment a version was released to, and when. A version has at most one per environment:
/// releasing it to the same environment again moves the date.
/// </summary>
public sealed record ReleaseNoteReleaseDto
{
    /// <summary>The environment, spelled as the release step named it (for example <c>Production</c>).</summary>
    public string Environment { get; init; }

    /// <summary>When the version was released to <see cref="Environment"/>, in UTC.</summary>
    public DateTime ReleasedUtc { get; init; }
}
