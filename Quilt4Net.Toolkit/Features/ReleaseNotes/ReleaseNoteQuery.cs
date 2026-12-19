namespace Quilt4Net.Toolkit.Features.ReleaseNotes;

/// <summary>
/// Narrows a release-note read. Every property is optional; <c>null</c> or a default instance reads
/// every posted version of the toolkit's configured application.
/// </summary>
public sealed record ReleaseNoteQuery
{
    /// <summary>
    /// Count only versions released to this environment, so an application running in Production does
    /// not show notes for a version that only reached a test environment. <c>null</c> counts every
    /// posted version, released or not. Matched exactly as written.
    /// </summary>
    public string Environment { get; init; }

    /// <summary>
    /// Include pre-release versions such as <c>2.0.0-beta.1</c> in a range. Off by default: most end
    /// users should not be told about a beta. Has no effect when one version is asked for by name.
    /// </summary>
    public bool IncludePreRelease { get; init; }

    /// <summary>The application to read; <c>null</c> uses the toolkit's configured application name.</summary>
    public string Application { get; init; }
}
