namespace Quilt4Net.Toolkit.Features.Issue;

/// <summary>
/// Creates a project. Requires an API key carrying the <c>issue:manage</c> scope.
/// </summary>
public record CreateIssueProjectRequest
{
    /// <summary>
    /// The project's identity: lower-case letters, digits and hyphens, such as <c>game-a</c>. Required,
    /// unique within the team, and fixed once created.
    /// </summary>
    public required string Key { get; init; }

    /// <summary>The name shown to people. Required.</summary>
    public required string Name { get; init; }

    /// <summary>Display order, ascending. Placed last when omitted.</summary>
    public int? Order { get; init; }
}
