namespace Quilt4Net.Toolkit.Features.Documents;

/// <summary>A language a document text is written in.</summary>
public sealed record DocumentLanguageDto
{
    /// <summary>
    /// The team's key for the language. <see cref="Guid.Empty"/> is the team's default language, as in
    /// content.
    /// </summary>
    public Guid Key { get; init; }

    /// <summary>The language's ISO 639-1 code, such as <c>sv</c> or <c>en</c>, or <c>null</c> when the team has not given it one.</summary>
    public string Code { get; init; }
}
