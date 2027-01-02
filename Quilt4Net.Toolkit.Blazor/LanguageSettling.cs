namespace Quilt4Net.Toolkit.Blazor;

/// <summary>Holds a first read of content back until the selected language is known.</summary>
internal static class LanguageSettling
{
    /// <summary>
    /// How long a text is held back. After that it is read in the language selected so far, so that a slow
    /// server does not leave a page without text; the change event corrects it later.
    /// </summary>
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    public static async Task WaitUntilSettledAsync(this ILanguageStateService languages)
    {
        if (languages is LanguageStateService own)
        {
            await own.WhenSettledOrLateAsync();
            return;
        }

        try
        {
            await languages.WhenSettledAsync().WaitAsync(Limit);
        }
        catch (TimeoutException)
        {
        }
    }
}
