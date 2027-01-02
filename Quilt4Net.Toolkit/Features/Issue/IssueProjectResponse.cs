namespace Quilt4Net.Toolkit.Features.Issue;

/// <summary>
/// A project: a named set of issues within a team.
/// </summary>
/// <remarks>
/// Every issue belongs to exactly one project. Issue numbers, links, members and the workflow are shared
/// by the whole team, so an issue keeps its number when it is moved and a link may cross projects.
/// </remarks>
public record IssueProjectResponse
{
    /// <summary>
    /// The project's identity, unique within the team and fixed once created. This is what an issue
    /// refers to, and what the project arguments take.
    /// </summary>
    public required string Key { get; init; }

    /// <summary>The name shown to people. Can be changed without touching any issue.</summary>
    public required string Name { get; init; }

    /// <summary>Display order, ascending.</summary>
    public required int Order { get; init; }

    /// <summary>
    /// Whether this is the team's default project: the one holding every issue that names no project.
    /// Exactly one project is the default, and it cannot be deleted.
    /// </summary>
    public required bool IsDefault { get; init; }

    /// <summary>
    /// How many issues the project holds, finished ones included. A project that holds any cannot be
    /// deleted.
    /// </summary>
    public required int IssueCount { get; init; }
}
