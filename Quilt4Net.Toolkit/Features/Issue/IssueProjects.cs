namespace Quilt4Net.Toolkit.Features.Issue;

/// <summary>
/// Well-known values for the project argument of <see cref="IIssueService"/> and for
/// <see cref="IssueOptions.Project"/>.
/// </summary>
public static class IssueProjects
{
    /// <summary>
    /// Every project on the team. Reads across all of them, also when
    /// <see cref="IssueOptions.Project"/> narrows the connection to one.
    /// </summary>
    public const string All = "*";
}
