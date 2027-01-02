namespace Quilt4Net.Toolkit.Features.Issue;

/// <summary>
/// Renames or reorders a project. Requires an API key carrying the <c>issue:manage</c> scope.
/// </summary>
/// <remarks>The key is absent because it is fixed: issues and connections refer to it.</remarks>
public record UpdateIssueProjectRequest
{
    /// <summary>The name shown to people. Required.</summary>
    public required string Name { get; init; }

    /// <summary>Display order, ascending. Left as it is when omitted.</summary>
    public int? Order { get; init; }
}
