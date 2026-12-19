namespace Quilt4Net.Toolkit.Features.ReleaseNotes;

/// <summary>
/// One change in a version's release note: a line of text and an optional label saying what kind of
/// change it is.
/// </summary>
public sealed record ReleaseNoteChangeDto
{
    /// <summary>
    /// What kind of change this is, as the publisher wrote it: one of <see cref="ReleaseNoteLabels"/>
    /// or any other text. <c>null</c> when the change has no label.
    /// </summary>
    public string Label { get; init; }

    /// <summary>What changed.</summary>
    public string Text { get; init; }
}
