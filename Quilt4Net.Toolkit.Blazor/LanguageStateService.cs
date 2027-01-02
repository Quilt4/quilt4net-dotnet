using System.Diagnostics;
using Blazored.LocalStorage;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Quilt4Net.Toolkit.Features.Content;

namespace Quilt4Net.Toolkit.Blazor;

internal class LanguageStateService : ILanguageStateService
{
    private readonly ILanguageService _languageService;
    private readonly ILocalStorageService _localStorageService;
    private readonly IRemoteContentCallService _remoteContentCallService;
    private readonly ILogger<LanguageStateService> _logger;
    private Language _selected;
    private bool _developerMode;
    private readonly Language _defaultLanguage;
    private readonly Lock _gate = new();
    private readonly Task _settled;
    private readonly Task _settledOrLate;

    public LanguageStateService(ILanguageService languageService, ILocalStorageService localStorageService, IRemoteContentCallService remoteContentCallService, ILogger<LanguageStateService> logger)
    {
        _languageService = languageService;
        _localStorageService = localStorageService;
        _remoteContentCallService = remoteContentCallService;
        _logger = logger;
        _defaultLanguage = new Language { Name = null };
        _selected = _defaultLanguage;
        Languages = [_selected];

        _settled = Task.Run(RestoreAsync);
        _settledOrLate = Task.WhenAny(_settled, Task.Delay(LanguageSettling.Limit));
    }

    /// <inheritdoc />
    public Task WhenSettledAsync() => _settled;

    /// <summary>Completes when the language is settled, or when it has taken too long to hold texts back for.</summary>
    internal Task WhenSettledOrLateAsync() => _settledOrLate;

    private async Task RestoreAsync()
    {
        try
        {
            var stored = ReadStoredKeyAsync();
            Apply(await LoadAsync(false), await stored, store: false);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Could not load the languages. Content is shown in the default language.");
        }
    }

    private async Task<Guid?> ReadStoredKeyAsync()
    {
        try
        {
            return await _localStorageService.GetItemAsync<Guid?>("Language.Selected");
        }
        catch (Exception e)
        {
            // Expected while prerendering, when there is no browser to ask, and when the browser is already gone.
            _logger.LogDebug(e, "The stored language could not be read.");
            return null;
        }
    }

    /// <summary>
    /// Takes a loaded list and selects from it: the language that is selected already, else the stored one, else
    /// the first. The events are raised once the selection is final.
    /// </summary>
    private void Apply(Language[] languages, Guid? storedKey, bool store)
    {
        Language from;
        Language to;
        lock (_gate)
        {
            from = _selected;
            var key = ReferenceEquals(from, _defaultLanguage) ? storedKey : from?.Key;
            to = languages.FirstOrDefault(x => x.Key == key) ?? languages.FirstOrDefault() ?? _defaultLanguage;
            Languages = languages;
            _selected = to;
        }

        if (from?.Key != to.Key) OnSelectedChanged(from, to, store);
        LanguageLoadedEvent?.Invoke(this, new LanguageLoadedEventArgs());
    }

    public event EventHandler<LanguageLoadedEventArgs> LanguageLoadedEvent;
    public event EventHandler<LanguageChangedEventArgs> LanguageChangedEvent;
    public event EventHandler<DeveloperModeEventArgs> DeveloperModeEvent;

    public bool DeveloperMode
    {
        get => _developerMode;
        set
        {
            if (_developerMode == value) return;
            _developerMode = value;
            _logger.LogDebug("Developer mode set to {DeveloperMode}; reloading languages.", value);
            Task.Run(async () =>
            {
                await ReloadAsync(false);
                DeveloperModeEvent?.Invoke(this, new DeveloperModeEventArgs(value));
            });
        }
    }

    public Task<Language[]> ReloadAsync()
    {
        return ReloadAsync(true);
    }

    public async Task<Language[]> ReloadAsync(bool forceReload)
    {
        // The stored language is selected first, or this reload would settle on the first one in the list.
        await _settled;

        var languages = await LoadAsync(forceReload);
        Apply(languages, storedKey: null, store: true);
        return languages;
    }

    private async Task<Language[]> LoadAsync(bool forceReload)
    {
        // #132: bracket the language reload with timing so a spinning selector can be attributed to
        // the language load specifically. Debug — opt-in via log config.
        var sw = Stopwatch.StartNew();
        _logger.LogDebug("Reloading languages (forceReload: {ForceReload}, developerMode: {DeveloperMode}).", forceReload, DeveloperMode);
        var languages = await _languageService.GetLanguagesAsync(forceReload);
        if (DeveloperMode)
        {
            // Two pseudo-languages, deliberately separate: "X" answers "is this string managed content
            // at all?", "Key" answers "which key produced it?" — the question you have immediately
            // afterwards, when you want to change the text.
            languages = languages.Union([
                new Language
                {
                    Name = "X",
                    Key = Language.DeveloperLanguageKey,
                    Developer = true
                },
                new Language
                {
                    Name = "Key",
                    Key = Language.KeyLanguageKey,
                    Developer = true
                }
            ]).ToArray();
        }

        _logger.LogDebug("Languages reloaded in {Elapsed}ms: {Count} language(s).",
            sw.ElapsedMilliseconds, languages.Length);

        return languages;
    }

    public Language Selected
    {
        get => _selected;
        set
        {
            Language from;
            lock (_gate)
            {
                from = _selected;

                // Before the languages are loaded the default language is a choice too: it must win over the stored one.
                if (from?.Key == value?.Key && !ReferenceEquals(from, _defaultLanguage)) return;
                _selected = value;
            }

            if (from?.Key != value?.Key) OnSelectedChanged(from, value, store: true);
        }
    }

    private void OnSelectedChanged(Language from, Language to, bool store)
    {
        _logger.LogDebug("Selected language changing from '{From}' to '{To}' (key {Key}); raising LanguageChangedEvent to trigger content reload.",
            from?.Name, to?.Name, to?.Key);
        if (store) _ = Task.Run(() => StoreAsync(to));
        WarmSelected(to);
        LanguageChangedEvent?.Invoke(this, new LanguageChangedEventArgs());
    }

    private async Task StoreAsync(Language language)
    {
        try
        {
            await _localStorageService.SetItemAsync("Language.Selected", language.Key);
        }
        catch (InvalidOperationException) { /* JS interop unavailable — selection persists for the lifetime of this session only. */ }
        catch (JSDisconnectedException) { /* Circuit disposed mid-call — nowhere to persist. */ }
    }

    /// <summary>
    /// Best-effort bulk warm-up of a newly-selected non-default language so subsequent renders in
    /// that language hit cache instead of fanning out per key. Fire-and-forget — the per-key path
    /// still serves the current switch if the warm-up hasn't completed yet. The default language is
    /// warmed at startup by <see cref="ContentWarmupHostedService"/>, so it's skipped here.
    /// </summary>
    private void WarmSelected(Language language)
    {
        var key = language?.Key ?? Guid.Empty;
        if (key == Guid.Empty || Language.IsPseudo(key)) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await _remoteContentCallService.WarmCacheAsync(key);
            }
            catch
            {
                // Best-effort; the per-key path remains as the fallback.
            }
        });
    }

    // SelectByCode / SelectByName are default interface members on ILanguageStateService — they need
    // nothing this class has beyond Languages and Selected, so there is one implementation rather
    // than one per implementor.

    public Language[] Languages { get; set; }
}