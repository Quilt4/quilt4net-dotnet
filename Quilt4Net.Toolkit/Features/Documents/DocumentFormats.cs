namespace Quilt4Net.Toolkit.Features.Documents;

/// <summary>
/// Suggested values for a document text's <c>Format</c>. The format is free text, so a publisher may
/// use any other value; these are the ones a reader can expect to recognise.
/// </summary>
public static class DocumentFormats
{
    /// <summary>Plain text, shown as it is.</summary>
    public const string PlainText = "text/plain";

    /// <summary>Markdown, rendered by the reader.</summary>
    public const string Markdown = "text/markdown";

    /// <summary>HTML. The server stores it verbatim and never sanitises it, so a reader that renders it decides how far to trust the publisher.</summary>
    public const string Html = "text/html";
}
