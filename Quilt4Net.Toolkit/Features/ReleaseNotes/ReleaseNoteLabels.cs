namespace Quilt4Net.Toolkit.Features.ReleaseNotes;

/// <summary>
/// Suggested labels for a release-note change. A label is free text and the server accepts any;
/// these exist so publishers who mean the same thing spell it the same way.
/// </summary>
public static class ReleaseNoteLabels
{
    /// <summary>Something new the user can do.</summary>
    public const string Feature = "Feature";

    /// <summary>Something that did not work and now does.</summary>
    public const string Bugfix = "Bugfix";

    /// <summary>A change under the surface: dependencies, performance, infrastructure.</summary>
    public const string Technical = "Technical";
}
