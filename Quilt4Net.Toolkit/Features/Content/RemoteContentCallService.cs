using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Quilt4Net.Toolkit.Framework;

namespace Quilt4Net.Toolkit.Features.Content;

internal class RemoteContentCallService : IRemoteContentCallService, IContentStore, IDisposable
{
    private static readonly TimeSpan FallbackCacheDuration = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The longest Retry-After a warm-up will wait out in place. Beyond this the periodic re-warm is
    /// the better mechanism — it already runs on a timer, and a background task parked for minutes is
    /// harder to reason about than one that simply tries again later.
    /// </summary>
    private static readonly TimeSpan MaxWarmUpRetryWait = TimeSpan.FromSeconds(30);

    private readonly Meter _meter;
    private readonly Counter<long> _resolutions;
    private readonly Histogram<double> _resolutionDuration;

    private readonly EnvironmentName _environmentName;
    private readonly ContentOptions _contentOptions;
    private readonly ILogger<RemoteContentCallService> _logger;
    private readonly ConcurrentDictionary<string, CachedContent> _localCache = new();
    private readonly ConcurrentDictionary<string, TimeSpan> _lastKnownTtl = new();
    private readonly ConcurrentDictionary<string, bool> _refreshInProgress = new();
    private readonly FailureBackoff _failureBackoff = new();
    private readonly ConcurrentDictionary<Guid, byte> _warmedLanguages = new();
    private readonly ConcurrentDictionary<Guid, ContentWarmUp> _warmUps = new();

    /// <summary>Every application and language read so far, with the server's time of its last bulk load.</summary>
    private readonly ConcurrentDictionary<(string Application, Guid LanguageKey), DateTime?> _sets = new();

    /// <summary>The bulk loads on their way.</summary>
    private readonly ConcurrentDictionary<(string Application, Guid LanguageKey), Task> _loads = new();

    /// <summary>The application and language pairs whose last bulk load failed.</summary>
    private readonly ConcurrentDictionary<(string Application, Guid LanguageKey), FailedLoad> _failedLoads = new();

    /// <summary>
    /// How long the texts held are left alone while the bulk load keeps failing. After that they are read key by
    /// key again, in case only the bulk endpoint is out of order.
    /// </summary>
    internal TimeSpan BulkOnlyLimit { get; set; } = TimeSpan.FromMinutes(15);

    private sealed record FailedLoad(DateTime SinceUtc, int Failures, DateTime RetryAt);

    /// <summary>Keys whose answer came after the caller stopped waiting, about to be told of.</summary>
    private readonly Dictionary<(string Application, Guid LanguageKey), HashSet<string>> _lateKeys = new();

    /// <summary>How long late answers are collected before they are told of.</summary>
    private static readonly TimeSpan LateAnswerWindow = TimeSpan.FromMilliseconds(50);

    /// <summary>When a key was removed, so that an answer read before that does not bring it back.</summary>
    private readonly Dictionary<string, DateTime> _removed = new();

    /// <summary>Held while deciding which of two values to keep. Reads do not take it.</summary>
    private readonly Lock _writeLock = new();
    private long _observedContentTtlTicks;
    private int _missingApiKeyWarned;
    private Language[] _languages;
    private DateTime _languagesValidTo;
    private TimeSpan _lastKnownLanguageTtl;
    private readonly RequestBatcher<GetContentRequest, HttpResponseMessage> _batcher;
    private int _batchUnsupported;

    /// <summary>Named <see cref="IHttpClientFactory"/> client for content calls to Quilt4Net.Server.</summary>
    public const string HttpClientName = "Quilt4Net.Content";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ContentDeliveryService _delivery;

    public RemoteContentCallService(EnvironmentName environmentName, IOptions<ContentOptions> contentOptions, IHttpClientFactory httpClientFactory, ContentDeliveryService delivery, ILogger<RemoteContentCallService> logger)
    {
        _environmentName = environmentName;
        _contentOptions = contentOptions.Value;
        _httpClientFactory = httpClientFactory;
        _delivery = delivery;
        _logger = logger;

        _meter = new Meter(Quilt4NetMetrics.ContentMeterName);
        _resolutions = _meter.CreateCounter<long>(Quilt4NetMetrics.ContentResolutions, "{resolution}",
            "Content resolutions, tagged by where the value came from.");
        _resolutionDuration = _meter.CreateHistogram<double>(Quilt4NetMetrics.ContentResolutionDuration, "ms",
            "How long a content resolution took, tagged by where the value came from.");
        _meter.CreateObservableGauge(Quilt4NetMetrics.ContentBackoffKeys, () => _failureBackoff.ActiveCount, "{key}",
            "Content keys currently held off by the failure back-off.");

        _batcher = new RequestBatcher<GetContentRequest, HttpResponseMessage>(SendBatchAsync, _contentOptions.BatchWindow, Math.Max(1, _contentOptions.BatchMaxSize));
    }

    public void Dispose() => _meter.Dispose();

    public event EventHandler SubscriptionChanged;

    public ContentSubscription Subscription => new()
    {
        Environment = _environmentName.Name,
        Sets = _sets.Keys.Select(x => new ContentSet { Application = x.Application, LanguageKey = x.LanguageKey }).ToArray(),
        Ttl = _contentOptions.CacheDuration
    };

    public void Apply(ContentUpdate update)
    {
        var application = update.Application ?? string.Empty;
        var changed = Take(application, update.LanguageKey, update.Items, update.ValidTo, update.ResolvedUtc, out _);
        foreach (var key in update.RemovedKeys ?? [])
        {
            if (Remove(BuildCacheKey(key, update.LanguageKey, application), update.ResolvedUtc)) changed.Add(key);
        }

        _delivery.Received(application, update.LanguageKey, changed);
    }

    public async Task<string> ReloadAsync(IReadOnlyCollection<ContentSetStarted> sets, CancellationToken cancellationToken)
    {
        string problem = null;
        foreach (var set in sets)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var application = set.Application ?? string.Empty;
            if (_loads.TryGetValue((application, set.LanguageKey), out var running)) await running.WaitAsync(cancellationToken);
            if (_sets.TryGetValue((application, set.LanguageKey), out var loadedUtc) && loadedUtc >= set.SinceUtc) continue;

            // Shared content has no bulk endpoint, so its keys are read again one by one, as they are used.
            if (application.Length == 0) Expire(application, set.LanguageKey);
            else problem = await LoadAsync(set.LanguageKey, application) ?? problem;
        }

        return problem;
    }

    private void Track(string application, Guid languageKey)
    {
        if (_sets.TryAdd((application ?? string.Empty, languageKey), null)) SubscriptionChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<(string Value, bool Success)> GetContentAsync(string key, string defaultValue, Guid languageKey, ContentFormat? contentType, string application = null, IReadOnlyDictionary<string, string> translations = null)
    {
        var result = await GetContentResultAsync(key, defaultValue, languageKey, contentType, application, translations);
        return (result.Value, result.Success);
    }

    public async Task<ContentResult> GetContentResultAsync(string key, string defaultValue, Guid languageKey, ContentFormat? contentType, string application = null, IReadOnlyDictionary<string, string> translations = null)
    {
        // Counted like any other resolution: these three short-circuit before the cache is consulted,
        // so without them the counter would silently under-report every render in developer mode or on
        // a host with no API key — the states where "why is nothing resolving" is most often asked.
        if (languageKey == Language.DeveloperLanguageKey)
        {
            RecordResolution(languageKey, ResolveApplication(application), 0, ContentSource.Developer, stale: false);
            return Result("X", true, ContentSource.Developer, false);
        }

        // The key language renders the key itself. Reported as Developer for the same reason it sits
        // here rather than deeper: it is the developer pseudo-language mechanism, and the overlay's
        // "this text is not real content" already says everything a distinct source could.
        if (languageKey == Language.KeyLanguageKey)
        {
            RecordResolution(languageKey, ResolveApplication(application), 0, ContentSource.Developer, stale: false);
            return Result(key, true, ContentSource.Developer, false);
        }

        defaultValue ??= $"No content for '{key}'.";

        if (languageKey == Language.NoApiKeyLanguageKey || string.IsNullOrEmpty(_contentOptions.ApiKey))
        {
            WarnMissingApiKeyOnce();
            RecordResolution(languageKey, ResolveApplication(application), 0, ContentSource.NoApiKey, stale: true);
            return Result(defaultValue, false, ContentSource.NoApiKey, true);
        }

        var sw = Stopwatch.StartNew();
        // Resolve effective application up front so cache key + request share the same value.
        // Convention: null -> lookup (options.Application or entry assembly name);
        // "" stays as "" (shared); value forwarded as-is.
        var effectiveApplication = ResolveApplication(application);
        var cacheKey = BuildCacheKey(key, languageKey, effectiveApplication);
        var fallbackValue = LocalFallback(defaultValue, languageKey, translations);
        Track(effectiveApplication, languageKey);

        try
        {
            var cached = Held(cacheKey, languageKey, translations);
            var needRefresh = cached == null || DateTime.UtcNow > cached.ValidTo;

            // Per-resolution result lines are Debug — they fire on every content read (typically a
            // 0ms cache hit) and flooded Information traces in production. Errors/warnings still log
            // at their original levels. Matches RemoteConfigCallService.
            if (!needRefresh)
            {
                // A negative-cache entry holds the caller's default, not server content. Report it as
                // Default so an unseeded key is never mistaken for a genuine cache hit from the second
                // render onwards. Success stays true either way — unchanged from the legacy tuple.
                var source = cached.IsDefault ? ContentSource.Default : ContentSource.Cache;
                LogResolved(key, languageKey, effectiveApplication, sw.ElapsedMilliseconds, source, stale: cached.IsDefault);
                return Result(cached.Value ?? defaultValue, true, source, cached.IsDefault, cached);
            }

            // The last bulk load failed. One more of those brings everything up to date, where a call per
            // key would only add to the load of a server that is slow already.
            if (RetryBulkLoad(effectiveApplication, languageKey) && cached is { IsDefault: false } && _contentOptions.StaleWhileRevalidate)
            {
                LogResolved(key, languageKey, effectiveApplication, sw.ElapsedMilliseconds, ContentSource.StaleCache, stale: true);
                return Result(cached.Value ?? defaultValue, true, ContentSource.StaleCache, true, cached);
            }

            // Stale-while-revalidate: return stale value immediately, refresh in background.
            // Disabled via options → fall through to a synchronous fetch so the caller gets a fresh value.
            if (cached != null && _contentOptions.StaleWhileRevalidate)
            {
                StartBackgroundRefresh(key, cacheKey, defaultValue, languageKey, contentType, effectiveApplication, translations);
                var source = cached.IsDefault ? ContentSource.Default : ContentSource.StaleCache;
                LogResolved(key, languageKey, effectiveApplication, sw.ElapsedMilliseconds, source, stale: true);
                return Result(cached.Value ?? defaultValue, true, source, true, cached);
            }

            // No cache (or stale-while-revalidate disabled) — fetch with timeout; the catch below
            // still falls back to any stale cached value on failure.
            var fetch = FetchContentWithTimeout(key, cacheKey, defaultValue, languageKey, contentType, sw, effectiveApplication, translations);

            // Bounded wait (#182). The first request for a key the server has never seen is a write:
            // the caller supplies the text, the server stores it, and the caller waits out the
            // storing — 1.5-3.3s measured, per key, on the render that first asks. The caller is
            // holding the correct text already, so past this point waiting buys nothing it does not
            // already have.
            var wait = _contentOptions.MaterializationWait;
            if (wait > TimeSpan.Zero && !fetch.IsCompleted)
            {
                var winner = await Task.WhenAny(fetch, Task.Delay(wait));
                if (winner != fetch)
                {
                    // The fetch is deliberately left running: it still materializes the key and fills
                    // the cache, and a page that is open is told when the text is another than it got.
                    var shown = cached?.Value ?? fallbackValue;
                    _ = TellWhenAnsweredAsync(fetch, key, languageKey, effectiveApplication, shown);

                    var source = cached is { IsDefault: false } ? ContentSource.StaleCache : ContentSource.Default;
                    LogResolved(key, languageKey, effectiveApplication, sw.ElapsedMilliseconds, source, stale: true);
                    return Result(shown, true, source, true, cached);
                }
            }

            return await fetch;
        }
        catch (Exception e)
        {
            _localCache.TryGetValue(cacheKey, out var stale);
            var staleValue = stale?.Value ?? fallbackValue;
            _logger.LogError(e, "{Message} Using stale cache or fallback for key {Key}.", e.Message, key);
            CacheFailure(cacheKey, staleValue);
            var source = stale is { IsDefault: false } ? ContentSource.StaleCache : ContentSource.Default;
            LogResolved(key, languageKey, effectiveApplication, sw.ElapsedMilliseconds, source, stale: true);
            return Result(staleValue, false, source, true);
        }
    }

    /// <summary>Waits for an answer nobody waits for any more, and tells those who show another text.</summary>
    private async Task TellWhenAnsweredAsync(Task<ContentResult> fetch, string key, Guid languageKey, string application, string shown)
    {
        try
        {
            var result = await fetch;
            if (!result.Success || result.Value == shown) return;

            // Answers to the keys of one page arrive at about the same time. They are told of together, so that
            // a component with many keys reads them again once.
            var set = (application ?? string.Empty, languageKey);
            lock (_lateKeys)
            {
                if (_lateKeys.TryGetValue(set, out var waiting))
                {
                    waiting.Add(key);
                    return;
                }

                _lateKeys[set] = [key];
            }

            await Task.Delay(LateAnswerWindow);

            HashSet<string> keys;
            lock (_lateKeys) _lateKeys.Remove(set, out keys);
            _delivery.Changed(set.Item1, languageKey, keys);
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "The late answer for '{Key}' could not be passed on.", key);
        }
    }

    private static ContentResult Result(string value, bool success, ContentSource source, bool stale, CachedContent metadata = null)
    {
        return new ContentResult
        {
            Value = value,
            Success = success,
            Source = source,
            Stale = stale,
            // Carried from the cache entry (or the fetch that just filled it) so a cache hit reports
            // the same fallback provenance as the server call did. Absent for the paths that never
            // reached the server — no API key, developer language, a hard failure — where "unknown"
            // is the honest answer rather than "no fallback".
            ServedLanguageKey = metadata?.ServedLanguageKey,
            FallbackReason = metadata?.FallbackReason ?? ContentFallbackReason.Unknown,
            IsStageFallback = metadata?.IsStageFallback ?? false,
        };
    }

    // Content was registered but cannot reach the server, so every value silently falls back to its
    // default. Warning rather than Error: nothing failed — the app renders correctly, and a key-less
    // setup is a legitimate local/dev state (hence Language.NoApiKeyLanguageKey). Logged once per
    // process: this is a startup misconfiguration, and the check runs on every single read.
    private void WarnMissingApiKeyOnce()
    {
        if (Interlocked.Exchange(ref _missingApiKeyWarned, 1) != 0) return;
        _logger.LogWarning(
            "No Quilt4Net content API key is configured. Every content value will fall back to its default and no lookups will be attempted. Set ContentOptions.ApiKey to enable content.");
    }

    public async Task SetContentAsync(string key, string value, Guid languageKey, ContentFormat contentType, string application = null)
    {
        if (string.IsNullOrEmpty(value)) throw new ArgumentNullException(nameof(value), $"No {nameof(value)} provided for key '{key}'.");

        try
        {
            var effectiveApplication = ResolveApplication(application);
            var setContentRequest = new SetContentRequest
            {
                Key = key,
                LanguageKey = languageKey,
                Application = effectiveApplication,
                Environment = _environmentName.Name,
                Instance = null, //_options.InstanceLoader?.Invoke(_serviceProvider),
                Value = $"{value}",
                ContentType = contentType
            };

            using var client = GetHttpClient();
            var address = "Api/Content";
            var response = await client.PostAsJsonAsync(address, setContentRequest);
            response.EnsureSuccessStatusCode();

            // This instance's cache is cleared immediately, but OTHER clients keep serving their
            // cached value until their own TTL expires (or StaleWhileRevalidate refreshes it) — so a
            // write is not instantly visible fleet-wide. Surface that as an informational hint.
            _localCache.TryRemove(BuildCacheKey(key, languageKey, effectiveApplication), out _);
            _logger.LogInformation(
                "Content '{Key}' updated. This client's cache was cleared; other clients will pick up the change after their cache TTL expires.",
                key);
        }
        catch (Exception e)
        {
            _logger.LogError(e, e.Message);
            throw;
        }
    }

    public async Task<ContentResult> RegisterDefaultAsync(string key, string defaultValue, Guid languageKey, ContentFormat contentType, string application = null)
    {
        if (Language.IsPseudo(languageKey) || string.IsNullOrEmpty(_contentOptions.ApiKey)) return Result(defaultValue, false, ContentSource.NoApiKey, true);

        // A read that carries the default, past the cache. The server stores the default when there is no text
        // for the key, and otherwise answers with the text it has.
        var effectiveApplication = ResolveApplication(application);
        return await FetchContentWithTimeout(key, BuildCacheKey(key, languageKey, effectiveApplication), defaultValue, languageKey, contentType, Stopwatch.StartNew(), effectiveApplication);
    }

    public async Task<Language[]> GetLanguagesAsync(bool forceReload)
    {
        if (string.IsNullOrEmpty(_contentOptions.ApiKey)) return [new Language { Name = "No ApiKey provided.", Key = Language.NoApiKeyLanguageKey }];

        if (_languages != null && !forceReload && DateTime.UtcNow < _languagesValidTo)
        {
            // #132: trace cache-served language lists so a spinning selector can be told apart from
            // an actual server round-trip. Debug, opt-in via log config.
            _logger.LogDebug("Languages resolved from cache: {Count} language(s), valid to {ValidTo}.",
                _languages.Length, _languagesValidTo);
            return _languages;
        }

        var sw = Stopwatch.StartNew();
        var assemblyName = _contentOptions.Application ?? Assembly.GetEntryAssembly()?.GetName()?.Name;
        var address = $"Api/Language/{assemblyName}/{_environmentName.Name}";

        try
        {
            using var client = GetHttpClient();
            var response = await client.GetAsync(address);

            WarnIfSlow(sw.ElapsedMilliseconds, $"language load via '{address}'", (int)response.StatusCode, response.ReasonPhrase);

            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                await LogForbiddenAsync("Reading languages", response);
                _languagesValidTo = DateTime.UtcNow.Add(_lastKnownLanguageTtl > TimeSpan.Zero ? _lastKnownLanguageTtl : FallbackCacheDuration);
                return _languages ?? [];
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Unable to get languages from '{Address}'. Response was {StatusCode} {ReasonPhrase}. Returning cached or empty list.",
                    address, response.StatusCode, response.ReasonPhrase);
                _languagesValidTo = DateTime.UtcNow.Add(_lastKnownLanguageTtl > TimeSpan.Zero ? _lastKnownLanguageTtl : FallbackCacheDuration);
                return _languages ?? [];
            }

            var result = await response.Content.ReadFromJsonAsync<LanguageResponse>();
            _languages = result.Languages;
            _languagesValidTo = result.ValidTo;

            var langInterval = result.ValidTo - DateTime.UtcNow;
            if (langInterval > TimeSpan.Zero)
                _lastKnownLanguageTtl = langInterval;

            _logger.LogDebug("Languages loaded from '{Address}' in {Elapsed}ms: {Count} language(s), valid to {ValidTo}.",
                address, sw.ElapsedMilliseconds, _languages.Length, _languagesValidTo);

            return _languages;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "{Message} Returning cached or empty list.", e.Message);
            _languagesValidTo = DateTime.UtcNow.Add(_lastKnownLanguageTtl > TimeSpan.Zero ? _lastKnownLanguageTtl : FallbackCacheDuration);
            return _languages ?? [];
        }
    }

    public async Task ClearContentCacheAsync()
    {
        _localCache.Clear();
    }

    public async Task<IReadOnlyDictionary<string, string>> GetManyContentAsync(IReadOnlyCollection<ContentRequest> requests, Guid languageKey, ContentFormat? contentType, string application = null)
    {
        var result = new Dictionary<string, string>();
        if (requests == null || requests.Count == 0) return result;

        var effectiveApplication = ResolveApplication(application);

        // One bulk call instead of one per key, when this language has never been warmed. The
        // warm-up covers the default language plus ContentOptions.WarmUpLanguages; a language the
        // user picked at runtime is warmed once and then, in the warm-up's own words, "left to
        // expire into per-key fetching from then on" — which is exactly the case a view resolving
        // 40 keys lands in. Best-effort: if it fails, every key below simply takes the normal path.
        // One that has just failed is retried in the background by the reads below, and not waited for here.
        if (!_warmedLanguages.ContainsKey(languageKey) && !Language.IsPseudo(languageKey) && !_failedLoads.ContainsKey((effectiveApplication ?? string.Empty, languageKey)))
        {
            await WarmCacheAsync(languageKey, application);
        }

        // Cache hits first, and they cost nothing. Deliberately read straight from the cache rather
        // than going through GetContentAsync: that would re-check expiry per key and could kick off
        // 40 background refreshes at once, turning a fan-out we just removed into a fan-out nobody
        // can see.
        var uncached = new List<ContentRequest>();
        foreach (var request in requests)
        {
            if (string.IsNullOrEmpty(request?.Key)) continue;

            var cacheKey = BuildCacheKey(request.Key, languageKey, effectiveApplication);
            var cached = Held(cacheKey, languageKey, request.Translations);
            if (cached is { IsDefault: false } && DateTime.UtcNow <= cached.ValidTo)
            {
                result[request.Key] = cached.Value ?? request.DefaultValue;
            }
            else
            {
                uncached.Add(request);
            }
        }

        // What is left is keys the server has never materialized, or whose cache has expired. They
        // still cost a call each — there is no bulk resolve-or-create endpoint — but they no longer
        // block the caller for seconds apiece, and they run together rather than in sequence.
        if (uncached.Count > 0)
        {
            var pending = uncached
                .Select(async request =>
                {
                    var (value, _) = await GetContentAsync(request.Key, request.DefaultValue, languageKey, contentType, application, request.Translations);
                    return (request.Key, Value: value);
                })
                .ToArray();

            foreach (var (key, value) in await Task.WhenAll(pending))
            {
                result[key] = value;
            }
        }

        // Every requested key is present, resolved or not, so a caller never has to handle a miss.
        foreach (var request in requests)
        {
            if (!string.IsNullOrEmpty(request?.Key)) result.TryAdd(request.Key, LocalFallback(request.DefaultValue, languageKey, request.Translations));
        }

        return result;
    }

    public Task WarmCacheAsync(Guid languageKey, string application = null) => LoadAsync(languageKey, application);

    /// <summary>Loads a whole application and language in one call. Returns what went wrong, or null.</summary>
    private async Task<string> LoadAsync(Guid languageKey, string application)
    {
        if (string.IsNullOrEmpty(_contentOptions.ApiKey)) return null;
        if (Language.IsPseudo(languageKey)) return null;

        var effectiveApplication = ResolveApplication(application);
        if (string.IsNullOrEmpty(effectiveApplication)) return null;

        Track(effectiveApplication, languageKey);

        var set = (effectiveApplication, languageKey);
        var load = LoadSetAsync(effectiveApplication, languageKey, isRetry: false);
        _loads[set] = load;
        try
        {
            return await load;
        }
        finally
        {
            _loads.TryRemove(new KeyValuePair<(string, Guid), Task>(set, load));
        }
    }

    /// <summary>Remembers a failed bulk load, and returns how long to wait before the next one.</summary>
    private TimeSpan LoadFailed(string application, Guid languageKey, TimeSpan? retryAfter = null)
    {
        var now = DateTime.UtcNow;
        TimeSpan Wait(int failures) => retryAfter ?? FailureBackoff.Compute(failures, _contentOptions.FailureCacheDuration, _contentOptions.MaxFailureCacheDuration);
        var failed = _failedLoads.AddOrUpdate((application, languageKey),
            _ => new FailedLoad(now, 1, now.Add(Wait(1))),
            (_, last) => new FailedLoad(last.SinceUtc, last.Failures + 1, now.Add(Wait(last.Failures + 1))));
        return failed.RetryAt - now;
    }

    /// <summary>
    /// Starts the next attempt at a bulk load that failed, when it is due. Returns whether the texts held are to
    /// be left to it, and not read key by key.
    /// </summary>
    private bool RetryBulkLoad(string application, Guid languageKey)
    {
        var set = (application ?? string.Empty, languageKey);
        if (!_failedLoads.TryGetValue(set, out var failed)) return false;

        var now = DateTime.UtcNow;

        // Every read of a page comes here at the same time. The one that moves the mark makes the attempt, whose
        // outcome sets or removes it.
        if (now >= failed.RetryAt && _failedLoads.TryUpdate(set, failed with { RetryAt = DateTime.MaxValue }, failed))
        {
            _ = Task.Run(() => LoadAsync(languageKey, application));
        }

        return now - failed.SinceUtc < BulkOnlyLimit;
    }

    /// <summary>
    /// <paramref name="isRetry"/> stops a rate-limited warm-up retrying itself more than once: a
    /// second rejection falls through to the ordinary failure path rather than looping against a
    /// server that is still shedding. Returns what went wrong, or null.
    /// </summary>
    private async Task<string> LoadSetAsync(string effectiveApplication, Guid languageKey, bool isRetry)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = new CancellationTokenSource(_contentOptions.HttpTimeout);
            using var client = GetHttpClient();
            // The requested lifetime rides as a query parameter here rather than in the body: the bulk
            // endpoint takes none. A server that predates the parameter ignores it and answers with its
            // own lifetime, so this stays safe against an older server.
            var address = $"Api/Content/all/{Uri.EscapeDataString(effectiveApplication)}/{Uri.EscapeDataString(_environmentName.Name ?? "")}/{languageKey}{TtlQuery()}";
            var response = await client.GetAsync(address, cts.Token);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                const string problem = "The server has no bulk content endpoint; values load one at a time.";
                RecordWarmUp(languageKey, 0, problem);
                _failedLoads.TryRemove((effectiveApplication, languageKey), out _);
                _logger.LogInformation("Content warm-up endpoint unavailable (404) for application '{Application}' in environment '{Environment}', language '{LanguageKey}'. Server predates bulk content; falling back to per-key fetching.",
                    effectiveApplication, _environmentName.Name, languageKey);
                return problem;
            }

            // A rate-limited warm-up is the one failure worth waiting out rather than falling through.
            // Dropping to per-key fetching turns one shed call into hundreds — the exact burst the
            // server shed the call to avoid — so a 429 carrying a short Retry-After is honoured with a
            // single retry instead. Bounded: a long wait is left to the next periodic re-warm rather
            // than parked on a background task.
            if (response.StatusCode == HttpStatusCode.TooManyRequests && !isRetry)
            {
                var retryAfter = RetryAfterPolicy.Of(response);
                if (retryAfter != null && retryAfter <= MaxWarmUpRetryWait)
                {
                    _logger.LogWarning("Content warm-up rate limited (429) for application '{Application}', language '{LanguageKey}'. Retrying in {RetryAfter} rather than falling back to per-key fetching.",
                        effectiveApplication, languageKey, retryAfter);
                    await Task.Delay(retryAfter.Value);
                    return await LoadSetAsync(effectiveApplication, languageKey, isRetry: true);
                }

                const string problem = "Rate limited by the server; left to the next reload.";
                RecordWarmUp(languageKey, 0, problem);
                LoadFailed(effectiveApplication, languageKey, retryAfter);
                _logger.LogWarning("Content warm-up rate limited (429) for application '{Application}', language '{LanguageKey}'. Retry-After was {RetryAfter}; leaving it to the next periodic re-warm.",
                    effectiveApplication, languageKey, retryAfter?.ToString() ?? "absent");
                return problem;
            }

            if (!response.IsSuccessStatusCode)
            {
                // Coordinates and body, because warm-up is per language: without them a host warming
                // two languages sees one failure line that cannot say which one dropped to per-key
                // fetching, and no reason at all (#155). The success line above has always named
                // them, so a failure naming nothing was the odd one out.
                var body = await ReadErrorBodyAsync(response, cts.Token);
                var problem = $"{(int)response.StatusCode} {response.ReasonPhrase}. {body}".Trim();
                RecordWarmUp(languageKey, 0, problem);
                var retryIn = LoadFailed(effectiveApplication, languageKey, RetryAfterPolicy.Of(response));
                _logger.LogWarning("Content warm-up failed for application '{Application}' in environment '{Environment}', language '{LanguageKey}'. Response was {StatusCode} {ReasonPhrase}. {Body}Texts already loaded are kept. Trying again in {RetryIn}.",
                    effectiveApplication, _environmentName.Name, languageKey, response.StatusCode, response.ReasonPhrase, body, retryIn);
                return problem;
            }

            var result = await response.Content.ReadFromJsonAsync<GetAllContentResponse>(cancellationToken: cts.Token);
            if (result?.Items == null)
            {
                LoadFailed(effectiveApplication, languageKey);
                return "The server answered without content.";
            }

            var ttl = result.ValidTo - DateTime.UtcNow;
            var changed = Take(effectiveApplication, languageKey, result.Items, result.ValidTo, result.ResolvedUtc, out var kept);
            if (result.ResolvedUtc is { } resolvedUtc)
            {
                changed.UnionWith(DropMissing(effectiveApplication, languageKey, result.Items, resolvedUtc));
                _sets[(effectiveApplication, languageKey)] = resolvedUtc;
            }

            // Remembered so the periodic re-warm covers this language too, and so its interval can
            // follow the server's own lifetime rather than a guess. A language warmed once at
            // runtime — the user switching to Swedish — must keep being re-warmed, or it is exactly
            // the per-key fan-out this removes, just narrower.
            _warmedLanguages[languageKey] = 0;
            _failedLoads.TryRemove((effectiveApplication, languageKey), out _);
            RecordWarmUp(languageKey, result.Items.Length, null);
            if (ttl > TimeSpan.Zero) Interlocked.Exchange(ref _observedContentTtlTicks, ttl.Ticks);

            _logger.LogInformation("Content warm-up loaded {Count} item(s) in {Elapsed}ms for application '{Application}', language '{LanguageKey}'. ValidTo: {ValidTo}. Kept {Kept} newer cached value(s).",
                result.Items.Length, sw.ElapsedMilliseconds, effectiveApplication, languageKey, result.ValidTo, kept);
            _delivery.Received(effectiveApplication, languageKey, changed);
            return null;
        }
        catch (OperationCanceledException)
        {
            var problem = $"Timed out after {_contentOptions.HttpTimeout.TotalSeconds:0.#} s.";
            RecordWarmUp(languageKey, 0, problem);
            var retryIn = LoadFailed(effectiveApplication, languageKey);
            _logger.LogWarning("Content warm-up timed out after {Timeout}ms for application '{Application}' in environment '{Environment}', language '{LanguageKey}'. Texts already loaded are kept. Trying again in {RetryIn}.",
                _contentOptions.HttpTimeout.TotalMilliseconds, effectiveApplication, _environmentName.Name, languageKey, retryIn);
            return problem;
        }
        catch (Exception e)
        {
            RecordWarmUp(languageKey, 0, e.Message);
            var retryIn = LoadFailed(effectiveApplication, languageKey);
            _logger.LogError(e, "Content warm-up failed for application '{Application}' in environment '{Environment}', language '{LanguageKey}': {Message} Texts already loaded are kept. Trying again in {RetryIn}.",
                effectiveApplication, _environmentName.Name, languageKey, e.Message, retryIn);
            return e.Message;
        }
    }

    /// <summary>
    /// The error response body, trimmed to one log line, or an empty string when there is nothing
    /// useful to show. Bounded because the failing response is not always ours — a proxy or gateway
    /// in front of the server answers with a full HTML page, and that does not belong in a log.
    /// Never throws: this runs on a path that is already reporting a failure.
    /// </summary>
    /// <summary>How often a 403 is logged; every read in between falls back the same way.</summary>
    private static readonly TimeSpan ForbiddenLogInterval = TimeSpan.FromMinutes(5);

    private long _forbiddenLoggedAt;

    /// <summary>
    /// A 403 means the key lacks <c>content:read</c> or <c>language:read</c>, or the team has switched its
    /// Content off on the server - a choice, after which every read falls back to its default by design.
    /// So it is a warning with the server's own sentence, and at most once every
    /// <see cref="ForbiddenLogInterval"/>: a page of fifty keys would otherwise write fifty.
    /// </summary>
    private async Task LogForbiddenAsync(string what, HttpResponseMessage response)
    {
        var now = System.Environment.TickCount64;
        var last = Interlocked.Read(ref _forbiddenLoggedAt);
        if (last != 0 && now - last < (long)ForbiddenLogInterval.TotalMilliseconds) return;
        if (Interlocked.CompareExchange(ref _forbiddenLoggedAt, now, last) != last) return;

        var body = response.Content == null ? null : await response.Content.ReadAsStringAsync();
        var detail = ProblemResponse.DetailOf(body) ?? response.ReasonPhrase;
        _logger.LogWarning("{What} was refused (403): {Detail} Using default values; logged at most every {Minutes} minutes.",
            what, detail, ForbiddenLogInterval.TotalMinutes);
    }

    private static async Task<string> ReadErrorBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        const int maxLength = 200;
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(body)) return string.Empty;

            // One line: a problem-detail payload is multi-line JSON, and a log entry that wraps is
            // harder to scan than a truncated one.
            body = body.ReplaceLineEndings(" ").Trim();
            if (body.Length > maxLength) body = string.Concat(body.AsSpan(0, maxLength), "…");
            return $"Body: {body}. ";
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>Takes loaded or pushed values into use, and returns the keys whose text is another than before.</summary>
    private HashSet<string> Take(string application, Guid languageKey, IReadOnlyCollection<ContentItem> items, DateTime validTo, DateTime? resolvedUtc, out int kept)
    {
        var ttl = validTo - DateTime.UtcNow;
        var changed = new HashSet<string>();
        kept = 0;
        foreach (var item in items ?? [])
        {
            var cacheKey = BuildCacheKey(item.Key, languageKey, application);
            var incoming = new CachedContent
            {
                Value = item.Value,
                ValidTo = validTo,
                ServedLanguageKey = item.ServedLanguageKey,
                FallbackReason = item.FallbackReason,
                IsStageFallback = item.IsStageFallback,
                ResolvedUtc = resolvedUtc,
            };

            lock (_writeLock)
            {
                _localCache.TryGetValue(cacheKey, out var existing);
                if (IsRemovedSince(cacheKey, resolvedUtc) || (existing != null && ShouldKeepExisting(existing, incoming)))
                {
                    kept++;
                }
                else
                {
                    Write(cacheKey, incoming);
                    if (existing?.Value != incoming.Value) changed.Add(item.Key);
                }
            }

            if (ttl > TimeSpan.Zero) _lastKnownTtl[cacheKey] = ttl;
            _failureBackoff.Reset(cacheKey);
        }

        return changed;
    }

    /// <summary>
    /// Stores the answer of a single-key read and returns the value to use: a value the server read later,
    /// which arrived while the answer was on its way, goes before it.
    /// </summary>
    private CachedContent Store(string cacheKey, CachedContent incoming)
    {
        lock (_writeLock)
        {
            if (_localCache.TryGetValue(cacheKey, out var existing) && existing.ResolvedUtc > incoming.ResolvedUtc) return existing;
            if (!IsRemovedSince(cacheKey, incoming.ResolvedUtc)) Write(cacheKey, incoming);
            return incoming;
        }
    }

    private void Write(string cacheKey, CachedContent value)
    {
        _localCache[cacheKey] = value;
        _removed.Remove(cacheKey);
    }

    private bool IsRemovedSince(string cacheKey, DateTime? resolvedUtc) => _removed.TryGetValue(cacheKey, out var removedUtc) && removedUtc > resolvedUtc;

    /// <summary>Drops a key the server no longer has. Returns whether a value was held for it.</summary>
    private bool Remove(string cacheKey, DateTime resolvedUtc)
    {
        lock (_writeLock)
        {
            if (_localCache.TryGetValue(cacheKey, out var existing) && existing.ResolvedUtc > resolvedUtc) return false;

            _removed[cacheKey] = resolvedUtc;
            return _localCache.TryRemove(cacheKey, out existing) && !existing.IsDefault;
        }
    }

    /// <summary>Drops the values of a set that a later bulk load no longer has, and returns their keys.</summary>
    private IReadOnlyCollection<string> DropMissing(string application, Guid languageKey, IReadOnlyCollection<ContentItem> items, DateTime resolvedUtc)
    {
        var present = items.Select(x => x.Key).ToHashSet();
        return GetCachedEntries(languageKey)
            .Where(x => x.Application == application && x is { IsDefault: false, Value: not null } && !present.Contains(x.Key))
            .Select(x => x.Key)
            .Where(x => _localCache.TryGetValue(BuildCacheKey(x, languageKey, application), out var held) && held.ResolvedUtc != null)
            .Where(x => Remove(BuildCacheKey(x, languageKey, application), resolvedUtc))
            .ToArray();
    }

    /// <summary>Makes the next read of each value in the set ask the server again.</summary>
    private void Expire(string application, Guid languageKey)
    {
        foreach (var entry in GetCachedEntries(languageKey).Where(x => x.Application == application))
        {
            var cacheKey = BuildCacheKey(entry.Key, languageKey, application);
            lock (_writeLock)
            {
                if (_localCache.TryGetValue(cacheKey, out var held)) _localCache[cacheKey] = held with { ValidTo = DateTime.MinValue };
            }
        }
    }

    /// <summary>
    /// Whether a bulk warm-up result must leave an existing cache entry alone.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A bulk response is a <b>snapshot</b> taken when the request was issued, and warm-up is
    /// fire-and-forget: <c>LanguageStateService</c> starts it and raises
    /// <c>LanguageChangedEvent</c> in the same breath, so components take the per-key path
    /// concurrently. Without this guard the slower bulk response overwrites whatever those reads
    /// cached — including a value the server only produced <i>because</i> of them, such as a
    /// translation backfilled on first request. The user then sees the old language for the rest of
    /// the TTL, intermittently, depending on which response happened to land last.
    /// </para>
    /// <para>
    /// The value the server read later wins. A server that does not say when it read leaves
    /// <see cref="CachedContent.ValidTo"/> to double as that stamp: the TTL is a server constant, so a
    /// later <c>ValidTo</c> means the entry was written later.
    /// </para>
    /// </remarks>
    private static bool ShouldKeepExisting(CachedContent existing, CachedContent incoming)
    {
        // A negative entry stands in for a value the server never confirmed, and its ValidTo comes
        // from FailureCacheDuration rather than a real response — so it can easily outlast a
        // genuine warm-up value. Real content always wins over it, timestamps notwithstanding.
        if (existing.IsDefault) return false;
        if (existing.ResolvedUtc is { } held && incoming.ResolvedUtc is { } offered) return held > offered;

        return existing.ValidTo > incoming.ValidTo;
    }

    public async Task WarmConfiguredLanguagesAsync(string application = null)
    {
        if (string.IsNullOrEmpty(_contentOptions.ApiKey)) return;

        // The default language (Guid.Empty) is always warmed — this is the pre-existing behaviour.
        await WarmCacheAsync(Guid.Empty, application);

        var warmed = new HashSet<Guid> { Guid.Empty };

        if (_contentOptions.WarmUpLanguages is { Count: > 0 })
        {
            // Configured languages are named; resolve names -> keys against the server's language list.
            var languages = await GetLanguagesAsync(forceReload: false);
            foreach (var name in _contentOptions.WarmUpLanguages)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                var language = languages.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
                if (language == null)
                {
                    _logger.LogWarning("WarmUpLanguages: no language named '{Name}' on the server; skipping.", name);
                    continue;
                }
                if (!warmed.Add(language.Key)) continue; // already warmed (e.g. the default) — don't double-fetch
                await WarmCacheAsync(language.Key, application);
            }
        }

        // Languages nobody configured but somebody is actually using: warmed once by
        // LanguageStateService when selected, and left to expire into per-key fetching from then on.
        // Snapshotted first because WarmCacheAsync adds to the same collection.
        foreach (var languageKey in _warmedLanguages.Keys.ToArray())
        {
            if (!warmed.Add(languageKey)) continue;
            await WarmCacheAsync(languageKey, application);
        }
    }

    /// <inheritdoc />
    public TimeSpan? ObservedContentTtl
    {
        get
        {
            var ticks = Interlocked.Read(ref _observedContentTtlTicks);
            return ticks > 0 ? TimeSpan.FromTicks(ticks) : null;
        }
    }

    private async Task<ContentResult> FetchContentWithTimeout(string key, string cacheKey, string defaultValue, Guid languageKey, ContentFormat? contentType, Stopwatch sw, string effectiveApplication, IReadOnlyDictionary<string, string> translations = null)
    {
        // The request still carries the default-language text: the server seeds the default language
        // with it. Only what is shown locally, when the server does not answer, uses the fallback.
        var localFallback = LocalFallback(defaultValue, languageKey, translations);

        try
        {
            var request = new GetContentRequest
            {
                Key = key,
                LanguageKey = languageKey,
                Application = effectiveApplication,
                Environment = _environmentName.Name,
                Instance = null,
                DefaultValue = contentType == null ? null : $"{defaultValue}",
                ContentFormat = contentType,
                Translations = translations,
                Ttl = _contentOptions.CacheDuration
            };
            using var cts = new CancellationTokenSource(_contentOptions.HttpTimeout);
            var response = await SendContentRequestAsync(request, cts.Token);

            WarnIfSlow(sw.ElapsedMilliseconds, $"content load for '{key}' (language {languageKey})", (int)response.StatusCode, response.ReasonPhrase);

            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    // Information, not Debug: an unseeded key is actionable — someone should seed it —
                    // and Debug is not enabled in practice, so it was effectively invisible. Safe to
                    // raise because CacheFailure() below negative-caches the key, so this fires once
                    // per key per FailureCacheDuration rather than once per render. Still not a
                    // Warning: falling back to the caller's Default is the designed behaviour.
                    _logger.LogInformation("No content override for key '{Key}' (404). Using default value.", key);
                }
                else if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    // Warning, not Error: a 429 is the server applying backpressure, which is designed
                    // behaviour on both sides — not a fault to page someone about. Logging it at Error
                    // would make a healthy shed look like an outage, and under load it is the single
                    // most repeated line there is.
                    _logger.LogWarning("Rate limited (429) getting content for key '{Key}'. Backing off for {RetryAfter}.",
                        key, RetryAfterPolicy.Of(response)?.ToString() ?? "the default failure duration");
                }
                else if (response.StatusCode == HttpStatusCode.Forbidden)
                {
                    await LogForbiddenAsync("Reading content", response);
                }
                else
                {
                    _logger.LogError("Unable to get content for key '{Key}'. Response was {StatusCode} {ReasonPhrase}.",
                        key, response.StatusCode, response.ReasonPhrase);
                }

                // Prefer a value already cached over the caller's default. A 429 says nothing about the
                // content, so overwriting a good Swedish value with the English default would make
                // backpressure look like a translation regression — the half-translated page in
                // Toolkit issue #172. The other failure branches keep the same preference.
                var fallbackValue = HeldTextOr(cacheKey, localFallback);

                // Negative-cache either way so the key isn't re-requested (and re-logged) every
                // render — but for the content lifetime when the server answered 404, and only for
                // the back-off interval when the call actually failed.
                if (response.StatusCode == HttpStatusCode.NotFound) CacheNotFound(cacheKey, fallbackValue);
                else CacheFailure(cacheKey, fallbackValue, RetryAfterPolicy.Of(response));

                LogResolved(key, languageKey, effectiveApplication, sw.ElapsedMilliseconds, ContentSource.Default, stale: true);
                return Result(fallbackValue, false, ContentSource.Default, true);
            }

            var result = await response.Content.ReadFromJsonAsync<GetContentResponse>(cancellationToken: cts.Token);

            var interval = result.ValidTo - DateTime.UtcNow;
            if (interval > TimeSpan.Zero)
                _lastKnownTtl[cacheKey] = interval;
            _failureBackoff.Reset(cacheKey);

            var cached = new CachedContent
            {
                Value = result.Value,
                ValidTo = result.ValidTo,
                ReadByKey = true,
                ServedLanguageKey = result.ServedLanguageKey,
                FallbackReason = result.FallbackReason,
                IsStageFallback = result.IsStageFallback,
                ResolvedUtc = result.ResolvedUtc,
            };
            cached = Store(cacheKey, cached);

            LogResolved(key, languageKey, effectiveApplication, sw.ElapsedMilliseconds, ContentSource.Server, stale: false);
            return Result(cached.Value ?? defaultValue, true, ContentSource.Server, false, cached);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("HTTP request timed out for content '{Key}' after {Timeout}ms. Using the held or default value.",
                key, _contentOptions.HttpTimeout.TotalMilliseconds);
            var shown = HeldTextOr(cacheKey, localFallback);
            CacheFailure(cacheKey, shown);
            if (ArrivedMeanwhile(cacheKey) is { } arrived) return Result(arrived.Value ?? defaultValue, true, ContentSource.Cache, false, arrived);
            LogResolved(key, languageKey, effectiveApplication, sw.ElapsedMilliseconds, ContentSource.Default, stale: true);
            return Result(shown, false, ContentSource.Default, true);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "{Message} Using the held or default value for content key {Key}.", e.Message, key);
            var shown = HeldTextOr(cacheKey, localFallback);
            CacheFailure(cacheKey, shown);
            if (ArrivedMeanwhile(cacheKey) is { } arrived) return Result(arrived.Value ?? defaultValue, true, ContentSource.Cache, false, arrived);
            LogResolved(key, languageKey, effectiveApplication, sw.ElapsedMilliseconds, ContentSource.Default, stale: true);
            return Result(shown, false, ContentSource.Default, true);
        }
    }

    private void StartBackgroundRefresh(string key, string cacheKey, string defaultValue, Guid languageKey, ContentFormat? contentType, string effectiveApplication, IReadOnlyDictionary<string, string> translations = null)
    {
        if (!_refreshInProgress.TryAdd(cacheKey, true)) return;

        var fallbackValue = LocalFallback(defaultValue, languageKey, translations);

        _ = Task.Run(async () =>
        {
            try
            {
                var request = new GetContentRequest
                {
                    Key = key,
                    LanguageKey = languageKey,
                    Application = effectiveApplication,
                    Environment = _environmentName.Name,
                    Instance = null,
                    DefaultValue = contentType == null ? null : $"{defaultValue}",
                    ContentFormat = contentType,
                    Translations = translations,
                    Ttl = _contentOptions.CacheDuration
                };
                using var cts = new CancellationTokenSource(_contentOptions.HttpTimeout);
                var response = await SendContentRequestAsync(request, cts.Token);

                if (!response.IsSuccessStatusCode)
                {
                    if (response.StatusCode == HttpStatusCode.NotFound)
                    {
                        // Same reasoning as the foreground 404 above: actionable, and deduped by the
                        // negative cache to once per key per refresh cycle.
                        _logger.LogInformation("Background refresh for content '{Key}': no override (404). Keeping default value.", key);
                    }
                    else if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        _logger.LogWarning("Background refresh for content '{Key}' was rate limited (429). Backing off for {RetryAfter}.",
                            key, RetryAfterPolicy.Of(response)?.ToString() ?? "the default failure duration");
                    }
                    else if (response.StatusCode == HttpStatusCode.Forbidden)
                    {
                        await LogForbiddenAsync("Refreshing content", response);
                    }
                    else
                    {
                        _logger.LogError("Background refresh for content '{Key}' failed. Response was {StatusCode} {ReasonPhrase}.",
                            key, response.StatusCode, response.ReasonPhrase);
                    }
                    var staleValue = _localCache.TryGetValue(cacheKey, out var s) ? s.Value : fallbackValue;
                    if (response.StatusCode == HttpStatusCode.NotFound) CacheNotFound(cacheKey, staleValue);
                    else CacheFailure(cacheKey, staleValue, RetryAfterPolicy.Of(response));
                    return;
                }

                var result = await response.Content.ReadFromJsonAsync<GetContentResponse>(cancellationToken: cts.Token);

                var interval = result.ValidTo - DateTime.UtcNow;
                if (interval > TimeSpan.Zero)
                    _lastKnownTtl[cacheKey] = interval;
                _failureBackoff.Reset(cacheKey);

                var refreshed = new CachedContent
                {
                    Value = result.Value,
                    ValidTo = result.ValidTo,
                    ReadByKey = true,
                    ServedLanguageKey = result.ServedLanguageKey,
                    FallbackReason = result.FallbackReason,
                    IsStageFallback = result.IsStageFallback,
                    ResolvedUtc = result.ResolvedUtc,
                };
                Store(cacheKey, refreshed);
                _logger.LogInformation("Background refresh for content '{Key}' completed. ValidTo: {ValidTo}.",
                    key, result.ValidTo);
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("Background refresh for content '{Key}' timed out after {Timeout}ms.",
                    key, _contentOptions.HttpTimeout.TotalMilliseconds);
                var staleValue = _localCache.TryGetValue(cacheKey, out var s) ? s.Value : fallbackValue;
                CacheFailure(cacheKey, staleValue);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Background refresh for content '{Key}' failed: {Message}.", key, e.Message);
                var staleValue = _localCache.TryGetValue(cacheKey, out var s) ? s.Value : fallbackValue;
                CacheFailure(cacheKey, staleValue);
            }
            finally
            {
                _refreshInProgress.TryRemove(cacheKey, out _);
            }
        });
    }

    // #132 diagnostics: one consistent Debug line per content resolution, carrying the resolved
    // language + application so a slow or looping content load can be traced by key+language.
    // These fire on every read (typically a 0ms cache hit) so they stay at Debug — opt-in via the
    // category Quilt4Net.Toolkit.Features.Content.RemoteContentCallService at Debug.
    private void LogResolved(string key, Guid languageKey, string application, long elapsedMs, ContentSource source, bool stale)
    {
        _logger.LogDebug(
            "Content '{Key}' (language {LanguageKey}, application '{Application}') resolved in {Elapsed}ms. Source: {Source}, Stale: {Stale}.",
            key, languageKey, application ?? "", elapsedMs, source, stale);

        RecordResolution(languageKey, application, elapsedMs, source, stale);
    }

    /// <summary>
    /// The metric counterpart of <see cref="LogResolved"/>, emitted from the same call sites so the
    /// two can never disagree about what a resolution was.
    /// </summary>
    /// <remarks>
    /// The content <b>key</b> is deliberately not a tag — it is unbounded (1,283 in one reported
    /// application) and would blow up cardinality. Per-key volume stays in the Debug log, which
    /// already carries it. The configuration client tags its key, because a host has a handful of
    /// toggles rather than hundreds of keys.
    /// </remarks>
    private void RecordResolution(Guid languageKey, string application, long elapsedMs, ContentSource source, bool stale)
    {
        if (!_contentOptions.MetricsEnabled) return;

        var tags = new TagList
        {
            { "source", source.ToString() },
            { "application", application ?? "" },
            { "language", languageKey.ToString() },
            { "stale", stale },
        };

        _resolutions.Add(1, tags);
        _resolutionDuration.Record(elapsedMs, tags);
    }

    // #132 diagnostics: surface a genuinely slow server round-trip as a single Warning (visible
    // without Debug logging) so consumers can tell network latency apart from cache/render cost.
    // Gated by ContentOptions.SlowLogThreshold (TimeSpan.Zero disables). Only called after a
    // completed HTTP response, so a timeout — which already logs its own Warning — isn't double-counted.
    private void WarnIfSlow(long elapsedMs, string what, int statusCode, string reasonPhrase)
    {
        var threshold = _contentOptions.SlowLogThreshold;
        if (threshold <= TimeSpan.Zero || elapsedMs < threshold.TotalMilliseconds) return;
        _logger.LogWarning("Slow {What}: {Elapsed}ms → {StatusCode} {ReasonPhrase} (threshold {Threshold}ms).",
            what, elapsedMs, statusCode, reasonPhrase, (long)threshold.TotalMilliseconds);
    }

    /// <summary>
    /// What to show when the server has not answered: the caller's own text for the requested language
    /// when it supplied one, otherwise its default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A caller passes the default-language text plus, in <c>translations</c>, exact text for other
    /// languages by name. The server serves that text once it answers, but every local fallback used to
    /// return the default alone - so with Swedish selected and Swedish supplied, a new key rendered in
    /// English first. That was nearly every new key: the first render waits only
    /// <see cref="ContentOptions.MaterializationWait"/>, far less than the server takes to store a key.
    /// </para>
    /// <para>
    /// Names are matched the way the server matches them, case-insensitively against the language list.
    /// Only the list already in memory is consulted (the language selector loads it): fetching it here
    /// would put a network call on the path that exists because the network is slow.
    /// </para>
    /// </remarks>
    private string LocalFallback(string defaultValue, Guid languageKey, IReadOnlyDictionary<string, string> translations) =>
        SuppliedText(languageKey, translations) ?? defaultValue;

    private string SuppliedText(Guid languageKey, IReadOnlyDictionary<string, string> translations)
    {
        if (translations is not { Count: > 0 } || languageKey == Guid.Empty) return null;

        var name = _languages?.FirstOrDefault(l => l.Key == languageKey)?.Name;
        if (string.IsNullOrEmpty(name)) return null;

        foreach (var (language, value) in translations)
        {
            if (string.Equals(language, name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(value)) return value;
        }

        return null;
    }

    /// <summary>
    /// The value held for a key. A bulk load gives the text of another language for a key with no text in this
    /// one; when the caller supplies that text, the entry becomes the supplied text, due for a read by key.
    /// </summary>
    /// <remarks>
    /// The server stores a supplied translation only on a read by key, which a fresh entry prevents. The entry
    /// is replaced, not ignored, so the refresh is started once, a failure is held as for any other key, and
    /// what is shown meanwhile is in the right language. An answer to a read by key is left alone, since the
    /// server has then seen the text and asking on every render would not change its answer.
    /// </remarks>
    private CachedContent Held(string cacheKey, Guid languageKey, IReadOnlyDictionary<string, string> translations)
    {
        if (!_localCache.TryGetValue(cacheKey, out var held)) return null;
        if (!IsLoadedInAnotherLanguage(held, languageKey) || SuppliedText(languageKey, translations) is not { } supplied) return held;

        lock (_writeLock)
        {
            if (!_localCache.TryGetValue(cacheKey, out held) || !IsLoadedInAnotherLanguage(held, languageKey)) return held;

            var replacement = new CachedContent { Value = supplied, ValidTo = DateTime.MinValue, IsDefault = true };
            _localCache[cacheKey] = replacement;
            return replacement;
        }
    }

    /// <summary>The text held for a key, however old. A failed read says nothing about the text.</summary>
    private string HeldTextOr(string cacheKey, string fallback) => _localCache.TryGetValue(cacheKey, out var held) ? held.Value ?? fallback : fallback;

    private static bool IsLoadedInAnotherLanguage(CachedContent held, Guid languageKey) =>
        held is { IsDefault: false, ReadByKey: false, ServedLanguageKey: { } served } && served != languageKey;

    // Negative cache. IsDefault marks the entry as a fallback rather than server content, so a later
    // hit reports ContentSource.Default instead of masquerading as a cache hit.
    private void CacheFailure(string cacheKey, string value, TimeSpan? overrideDuration = null)
    {
        var duration = overrideDuration
                       ?? _failureBackoff.Next(cacheKey, _contentOptions.FailureCacheDuration, _contentOptions.MaxFailureCacheDuration);
        WriteNegative(cacheKey, value, duration);
    }

    /// <summary>
    /// Negative-cache after the server answered <c>404</c>. Held for the content lifetime, not the
    /// failure back-off — the key was resolved, and the answer is that no override exists.
    /// </summary>
    private void CacheNotFound(string cacheKey, string value)
    {
        _failureBackoff.Reset(cacheKey);
        WriteNegative(cacheKey, value, _lastKnownTtl.GetValueOrDefault(cacheKey, _contentOptions.NotFoundCacheDuration));
    }

    private void WriteNegative(string cacheKey, string value, TimeSpan duration)
    {
        var failureResponse = new CachedContent
        {
            Value = value,
            ValidTo = DateTime.UtcNow.Add(duration),
            IsDefault = true
        };
        lock (_writeLock)
        {
            if (ArrivedMeanwhile(cacheKey) == null) _localCache[cacheKey] = failureResponse;
        }
    }

    /// <summary>
    /// The value held when it is fresh and from the server. A read only goes to the server when there is no
    /// such value, so one that is there when the read fails was pushed or loaded in the meantime.
    /// </summary>
    private CachedContent ArrivedMeanwhile(string cacheKey) =>
        _localCache.TryGetValue(cacheKey, out var held) && !held.IsDefault && held.ValidTo > DateTime.UtcNow ? held : null;

    /// <summary>
    /// The <c>?ttl=</c> query for the bulk warm-up, or an empty string when no lifetime is requested.
    /// </summary>
    /// <remarks>
    /// Round-tripped as a constant-format <c>TimeSpan</c> ("c") rather than the current culture's, so
    /// a host running under a culture with different separators does not send something the server
    /// cannot parse — a failure that would appear only on some machines.
    /// </remarks>
    private string TtlQuery()
    {
        var ttl = _contentOptions.CacheDuration;
        if (ttl == null || ttl <= TimeSpan.Zero) return string.Empty;
        return $"?ttl={Uri.EscapeDataString(ttl.Value.ToString("c", System.Globalization.CultureInfo.InvariantCulture))}";
    }

    private string ResolveApplication(string application)
    {
        // The convention: null is the "default" sentinel — toolkit looks up the application.
        // "" is forwarded as-is (= shared). A non-empty value is forwarded as-is.
        if (application != null) return application;
        return _contentOptions.Application ?? Assembly.GetEntryAssembly()?.GetName()?.Name;
    }

    private static string BuildCacheKey(string key, Guid languageKey, string effectiveApplication)
    {
        // "" and null both mean "shared" so they collapse to the same cache slot.
        return $"{key}_{languageKey}|{effectiveApplication ?? ""}";
    }

    public IReadOnlyDictionary<Guid, int> GetCacheCountsByLanguage()
    {
        var counts = new Dictionary<Guid, int>();
        foreach (var cacheKey in _localCache.Keys)
        {
            if (!TryParseLanguageFromCacheKey(cacheKey, out var languageKey)) continue;
            counts[languageKey] = counts.GetValueOrDefault(languageKey) + 1;
        }
        return counts;
    }

    private void RecordWarmUp(Guid languageKey, int items, string problem)
        => _warmUps[languageKey] = new ContentWarmUp(DateTime.UtcNow, problem == null, items, problem);

    public IReadOnlyList<ContentCacheLanguageStatus> GetCacheStatus()
    {
        var entries = GetCachedEntries();
        return entries.GroupBy(x => x.LanguageKey).Select(g => g.Key).Union(_warmUps.Keys)
            .Select(language =>
            {
                var held = entries.Where(x => x.LanguageKey == language).ToArray();
                return new ContentCacheLanguageStatus(language, held.Length, held.Count(x => x.IsDefault),
                    held.Length == 0 ? null : held.Min(x => x.ValidTo), _warmUps.GetValueOrDefault(language));
            })
            .ToArray();
    }

    public IReadOnlyList<ContentCacheEntry> GetCachedEntries(Guid? languageKey = null)
    {
        var result = new List<ContentCacheEntry>();
        foreach (var (cacheKey, cached) in _localCache)
        {
            // BuildCacheKey's shape: "{key}_{languageKey}|{application}".
            if (!TryParseLanguageFromCacheKey(cacheKey, out var language)) continue;
            if (languageKey != null && language != languageKey) continue;
            var pipe = cacheKey.LastIndexOf('|');
            var key = cacheKey[..Math.Max(0, pipe - 37)];
            var reason = cached.FallbackReason is ContentFallbackReason.Unknown or ContentFallbackReason.None ? null : cached.FallbackReason.ToString();
            result.Add(new ContentCacheEntry(key, cacheKey[(pipe + 1)..], language, cached.Value, cached.ValidTo, cached.IsDefault, reason));
        }
        return result;
    }

    // Reverse of BuildCacheKey: the language key is the 36-char GUID immediately before the '|'
    // application delimiter (application names never contain '|'). Kept beside BuildCacheKey so the
    // two stay in sync if the format ever changes.
    private static bool TryParseLanguageFromCacheKey(string cacheKey, out Guid languageKey)
    {
        languageKey = Guid.Empty;
        var pipe = cacheKey.LastIndexOf('|');
        if (pipe < 36) return false;
        return Guid.TryParse(cacheKey.Substring(pipe - 36, 36), out languageKey);
    }

    private static string BuildKey(GetContentRequest request)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(request);
        var bytes = Encoding.UTF8.GetBytes(json);
        var base64 = Convert.ToBase64String(bytes);
        var payload = WebUtility.UrlEncode(base64);
        return payload;
    }

    /// <summary>
    /// Sends one key's request, batched with others made at about the same time unless batching is
    /// off or the server cannot take batches. The answer has the shape a single-key call would have
    /// had, so every caller handles it exactly as before.
    /// </summary>
    private Task<HttpResponseMessage> SendContentRequestAsync(GetContentRequest request, CancellationToken cancellationToken)
    {
        if (_contentOptions.BatchWindow <= TimeSpan.Zero || Volatile.Read(ref _batchUnsupported) == 1)
            return GetSingleAsync(request, cancellationToken);

        return _batcher.EnqueueAsync(request).WaitAsync(cancellationToken);
    }

    private async Task<HttpResponseMessage> GetSingleAsync(GetContentRequest request, CancellationToken cancellationToken)
    {
        using var client = GetHttpClient();
        return await client.GetAsync($"Api/Content/{BuildKey(request)}", cancellationToken);
    }

    private async Task<IReadOnlyList<HttpResponseMessage>> SendBatchAsync(IReadOnlyList<GetContentRequest> requests)
    {
        using var cts = new CancellationTokenSource(_contentOptions.HttpTimeout);

        // A key alone in its window gains nothing from a batch, and the single-key call works against
        // every server version.
        if (requests.Count == 1) return [await GetSingleAsync(requests[0], cts.Token)];

        HttpResponseMessage response;
        using (var client = GetHttpClient())
        {
            response = await client.PostAsJsonAsync("Api/Content/batch", new GetContentBatchRequest { Items = requests.ToArray() }, cts.Token);
        }

        using (response)
        {
            // The endpoint never answers 404 or 405 itself, so either means a server from before
            // batching. Remembered for the life of the process: asking again would cost every page a
            // wasted call.
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            {
                if (Interlocked.Exchange(ref _batchUnsupported, 1) == 0)
                    _logger.LogInformation("The content server does not accept batched requests ({StatusCode}); asking key by key.", (int)response.StatusCode);

                return await Task.WhenAll(requests.Select(async r =>
                {
                    using var single = new CancellationTokenSource(_contentOptions.HttpTimeout);
                    return await GetSingleAsync(r, single.Token);
                }));
            }

            // A failed batch fails each key the way its own call would have failed - same status,
            // same Retry-After - so back-off and logging stay per key.
            if (!response.IsSuccessStatusCode)
            {
                // The body travels with each key too, so a 403 can still say why (a switched-off feature).
                var body = await response.Content.ReadAsStringAsync(cts.Token);
                return requests.Select(_ =>
                {
                    var failed = new HttpResponseMessage(response.StatusCode) { ReasonPhrase = response.ReasonPhrase, Content = new StringContent(body) };
                    failed.Headers.RetryAfter = response.Headers.RetryAfter;
                    return failed;
                }).ToArray();
            }

            var batch = await response.Content.ReadFromJsonAsync<GetContentBatchResponse>(cancellationToken: cts.Token);
            if (batch?.Items == null || batch.Items.Length != requests.Count)
                throw new InvalidOperationException($"The content server answered a batch of {requests.Count} keys with {batch?.Items?.Length ?? 0} values.");

            return batch.Items.Select(item => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(item) }).ToArray();
        }
    }

    // Factory-created named client: BaseAddress + X-API-KEY are configured once at registration,
    // and the correlation-id handler is attached there. Disposing a factory client is the intended
    // usage (it returns the pooled handler), so existing `using var client = GetHttpClient();`
    // call sites stay correct.
    private HttpClient GetHttpClient() => _httpClientFactory.CreateClient(HttpClientName);
}
