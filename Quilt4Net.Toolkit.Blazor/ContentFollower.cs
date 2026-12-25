using Microsoft.Extensions.DependencyInjection;
using Quilt4Net.Toolkit.Features.Content;

namespace Quilt4Net.Toolkit.Blazor;

/// <summary>
/// Tells a component to read its content again: when the user changes language, and when one of the keys it
/// shows is changed on Quilt4Net. Stops when disposed.
/// </summary>
internal sealed class ContentFollower : IDisposable
{
    private readonly ILanguageStateService _languages;
    private readonly ContentChangeNotifier _changes;
    private readonly Func<IEnumerable<string>> _keys;
    private readonly Action _read;

    public ContentFollower(IServiceProvider services, Func<IEnumerable<string>> keys, Action read)
    {
        _languages = services.GetRequiredService<ILanguageStateService>();
        _changes = services.GetService<ContentChangeNotifier>();
        _keys = keys;
        _read = read;

        _languages.LanguageChangedEvent += OnLanguageChanged;
        if (_changes != null) _changes.ContentChanged += OnContentChanged;
    }

    public void Dispose()
    {
        _languages.LanguageChangedEvent -= OnLanguageChanged;
        if (_changes != null) _changes.ContentChanged -= OnContentChanged;
    }

    private void OnLanguageChanged(object sender, LanguageChangedEventArgs e) => _read();

    private void OnContentChanged(object sender, ContentChangedEventArgs e)
    {
        if (e.LanguageKey == (_languages.Selected?.Key ?? Guid.Empty) && _keys().Any(x => x != null && e.Keys.Contains(x))) _read();
    }
}
