using System.Text.RegularExpressions;

namespace Quilt4Net.Toolkit.Features.Documents;

/// <summary>
/// What a document name and a version may be. Both travel in a URL path, so both are kept to characters
/// that need no escaping there; the server refuses anything else with the same rules.
/// </summary>
public static partial class DocumentNames
{
    /// <summary>The longest name or version accepted.</summary>
    public const int MaxLength = 64;

    /// <summary>
    /// <c>true</c> for a document name: lower-case letters, digits and single hyphens, starting with a
    /// letter or digit, such as <c>toc</c>, <c>dpa</c> or <c>privacy-policy</c>.
    /// </summary>
    public static bool IsValidName(string name) => name is { Length: > 0 and <= MaxLength } && NamePattern().IsMatch(name);

    /// <summary>
    /// <c>true</c> for a version: letters, digits, dots, hyphens, underscores and plus signs, starting with a
    /// letter or digit, such as <c>3</c>, <c>2026-01</c> or <c>v2.1</c>.
    /// </summary>
    public static bool IsValidVersion(string version) => version is { Length: > 0 and <= MaxLength } && VersionPattern().IsMatch(version);

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex NamePattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._+-]*$")]
    private static partial Regex VersionPattern();
}
