using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quilt4Net.Toolkit.Framework;

namespace Quilt4Net.Toolkit.Features.FeatureToggle;

internal class RemoteConfigCallService : IRemoteConfigCallService, IConfigurationStore, IDisposable
{
    /// <summary>
    /// One value in memory. <c>FromServer</c> is false for an entry that only says when to try again after
    /// a failed read; it then carries the last value the server gave, if any.
    /// </summary>
    private sealed record CachedValue(string Application, string Value, DateTime ValidTo, DateTime? ResolvedUtc, bool FromServer);

    private readonly Meter _meter;
    private readonly Counter<long> _resolutions;
    private readonly Histogram<double> _resolutionDuration;

    /// <summary>Named <see cref="IHttpClientFactory"/> client for config/toggle calls to Quilt4Net.Server.</summary>
    public const string HttpClientName = "Quilt4Net.RemoteConfiguration";

    private readonly IServiceProvider _serviceProvider;
    private readonly EnvironmentName _environmentName;
    private readonly RemoteConfigurationOptions _options;
    private readonly ILogger<RemoteConfigCallService> _logger;
    private readonly ConfigurationDeliveryService _delivery;
    private readonly ConcurrentDictionary<string, CachedValue> _localCache = new();
    private readonly ConcurrentDictionary<string, bool> _refreshInProgress = new();
    private readonly FailureBackoff _failureBackoff = new();

    /// <summary>The share of the set's lifetime after which the hot-load is repeated, so entries are replaced before they expire.</summary>
    private const double HotLoadRefreshFraction = 0.8;

    private const string HotLoadUnsupportedProblem = "The Quilt4Net server does not offer every value in one call, so each value is read by itself when its lifetime runs out.";

    private static readonly TimeSpan UnknownHotLoadLifetime = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, Lazy<Task>> _initialHotLoads = new();
    private readonly ConcurrentDictionary<string, bool> _applications = new([new KeyValuePair<string, bool>(string.Empty, true)]);
    private readonly ConcurrentDictionary<string, DateTime> _hotLoadDue = new();
    private readonly ConcurrentDictionary<string, bool> _hotLoadInProgress = new();
    private int _hotLoadUnsupported;

    private const int MaxUsageItemsPerReport = 500;
    private static readonly TimeSpan StopFlushTimeout = TimeSpan.FromSeconds(2);
    private readonly ConcurrentDictionary<string, ConfigurationUsageItem> _usage = new();
    private long _usageFlushDueTicks;
    private int _usageFlushing;
    private int _usageUnsupported;

    public RemoteConfigCallService(IServiceProvider serviceProvider, EnvironmentName environmentName, IOptions<RemoteConfigurationOptions> options, ConfigurationDeliveryService delivery, ILogger<RemoteConfigCallService> logger)
    {
        _serviceProvider = serviceProvider;
        _environmentName = environmentName;
        _options = options.Value;
        _delivery = delivery;
        _logger = logger;

        serviceProvider.GetService<IHostApplicationLifetime>()?.ApplicationStopping.Register(FlushUsageOnStop);

        _meter = new Meter(Quilt4NetMetrics.ConfigurationMeterName);
        _resolutions = _meter.CreateCounter<long>(Quilt4NetMetrics.ConfigurationResolutions, "{resolution}",
            "Configuration resolutions, tagged by where the value came from and by key.");
        _resolutionDuration = _meter.CreateHistogram<double>(Quilt4NetMetrics.ConfigurationResolutionDuration, "ms",
            "How long a configuration resolution took, tagged by where the value came from and by key.");
        _meter.CreateObservableGauge(Quilt4NetMetrics.ConfigurationBackoffKeys, () => _failureBackoff.ActiveCount, "{key}",
            "Configuration keys currently held off by the failure back-off.");
    }

    public void Dispose() => _meter.Dispose();

    public event EventHandler SubscriptionChanged;

    public ConfigurationSubscription Subscription => new()
    {
        Environment = _environmentName.Name,
        Version = EntryVersion(),
        Applications = _applications.Keys.ToArray(),
        Ttl = _options.Ttl
    };

    public async Task<T> MakeCallAsync<T>(string key, T defaultValue, TimeSpan? ttl, string application = null)
    {
        var result = await MakeCallResultAsync(key, defaultValue, ttl, application);
        return result.Value;
    }

    public async Task<ConfigurationResult<T>> MakeCallResultAsync<T>(string key, T defaultValue, TimeSpan? ttl, string application = null)
    {
        ttl ??= _options.Ttl;
        var sw = Stopwatch.StartNew();

        // Resolve the effective application up front so the cache key, the
        // outbound request and the background refresh all use the same value.
        // Same toggle key with different applications is a different cache entry —
        // otherwise the second call returns the first call's value silently.
        var effectiveApplication = ResolveApplication(application);
        var cacheKey = BuildCacheKey(key, effectiveApplication);

        try
        {
            var changeType = ((T)Convert.ChangeType($"{defaultValue}", typeof(T)));
            if (!$"{changeType}".Equals($"{defaultValue}")) throw new NotSupportedException($"Value of type {typeof(T).Name} is not supported.");

            RecordUsage(key, effectiveApplication, $"{defaultValue}", cacheKey);
            await HotLoadAsync(effectiveApplication);

            _localCache.TryGetValue(cacheKey, out var cached);
            var needRefresh = cached == null || (DateTime.UtcNow > cached.ValidTo && !IsKeptCurrent(cached));

            // Per-resolution result lines are Debug — they fire on every flag check (typically a
            // 0ms cache hit) and produced ~449k Information traces/week per app in production.
            // Errors / warnings / actual value changes still log at their original levels.
            if (!needRefresh)
            {
                return ResolvedFromCache(key, defaultValue, cached, sw);
            }

            // Stale-while-revalidate: if we have a stale cached value, return it immediately
            // and refresh in the background. Disabled via options → fall through to a synchronous
            // fetch so the caller gets a fresh value.
            if (cached != null && _options.StaleWhileRevalidate)
            {
                StartBackgroundRefresh(key, cacheKey, defaultValue, ttl, effectiveApplication);
                var source = cached.Value == null ? ConfigurationSource.Fallback : ConfigurationSource.StaleCache;
                return Resolved(key, ValueOrDefault(cached.Value, defaultValue), source, true, sw);
            }

            // No cache (or stale-while-revalidate disabled) — fetch with timeout; the catch below
            // still falls back to any stale cached value on failure.
            return await FetchWithTimeout(key, cacheKey, defaultValue, ttl, sw, effectiveApplication);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "{Message} Using stale cache or fallback for key {Key}.", e.Message, key);
            if (_localCache.TryGetValue(cacheKey, out var stale))
            {
                CacheFailure(cacheKey, effectiveApplication, stale);
                var source = stale.Value == null ? ConfigurationSource.Fallback : ConfigurationSource.StaleCache;
                return Resolved(key, ValueOrDefault(stale.Value, defaultValue), source, true, sw);
            }
            return Resolved(key, defaultValue, ConfigurationSource.Fallback, true, sw);
        }
    }

    /// <summary>
    /// One place that both logs a resolution and states its provenance, so the two cannot disagree —
    /// the source used to be baked into each log template by hand and reported to no caller at all.
    /// </summary>
    private ConfigurationResult<T> Resolved<T>(string key, T value, ConfigurationSource source, bool stale, Stopwatch sw)
    {
        _logger.LogDebug("Configuration '{Key}' resolved in {Elapsed}ms. Source: {Source}, Stale: {Stale}, Value: '{Value}'.",
            key, sw.ElapsedMilliseconds, source, stale, value);

        if (_options.MetricsEnabled)
        {
            // The key IS a tag here, unlike content: a host has a handful of toggles rather than
            // hundreds of keys, and "which toggle is falling back" is the question an operator asks.
            var tags = new TagList
            {
                { "source", source.ToString() },
                { "key", key },
                { "application", _options.Application ?? "" },
                { "environment", _environmentName.Name ?? "" },
                { "stale", stale },
            };

            _resolutions.Add(1, tags);
            _resolutionDuration.Record(sw.ElapsedMilliseconds, tags);
        }

        return new ConfigurationResult<T> { Value = value, Source = source, Stale = stale };
    }

    private async Task<ConfigurationResult<T>> FetchWithTimeout<T>(string key, string cacheKey, T defaultValue, TimeSpan? ttl, Stopwatch sw, string effectiveApplication)
    {
        try
        {
            var assemblyName = Assembly.GetEntryAssembly()?.GetName();
            var request = new FeatureToggleRequest
            {
                Key = key,
                Application = effectiveApplication,
                Environment = _environmentName.Name,
                Instance = null,
                Version = $"{assemblyName?.Version}",
                DefaultValue = $"{defaultValue}",
                ValueType = typeof(T).Name,
                Ttl = ttl
            };
            var complexKey = BuildKey(request);

            using var cts = new CancellationTokenSource(_options.HttpTimeout);
            using var client = GetHttpClient();
            var address = $"Api/Configuration/{complexKey}";
            var response = await client.GetAsync(address, cts.Token);

            if (!response.IsSuccessStatusCode)
            {
                await LogNonSuccessAsync(key, response, background: false);

                // A refusal is a choice or a missing scope, not a passing fault, so it does not keep the old value.
                var lastKnown = response.StatusCode == HttpStatusCode.Forbidden ? null : _localCache.GetValueOrDefault(cacheKey);
                return ResolvedFromCache(key, defaultValue, CacheFailure(cacheKey, effectiveApplication, lastKnown, RetryAfterPolicy.Of(response)), sw);
            }

            var result = await response.Content.ReadFromJsonAsync<FeatureToggleResponse>(cancellationToken: cts.Token);

            var stored = Store(cacheKey, effectiveApplication, result);

            // The server answering with no value for the key is still the caller's fallback being
            // used, and that is what a caller asking about provenance needs to know. Not stale
            // though — this is a current answer, it just isn't a value.
            var served = stored.Value == null ? ConfigurationSource.Fallback : ConfigurationSource.Server;
            return Resolved(key, ValueOrDefault(stored.Value, defaultValue), served, false, sw);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("HTTP request timed out for configuration '{Key}' after {Timeout}ms. Using the last known value, or the default when there is none.",
                key, _options.HttpTimeout.TotalMilliseconds);
            return ResolvedFromCache(key, defaultValue, CacheFailure(cacheKey, effectiveApplication, _localCache.GetValueOrDefault(cacheKey)), sw);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "{Message} Using the last known value, or the default when there is none, for key {Key}.", e.Message, key);
            return ResolvedFromCache(key, defaultValue, CacheFailure(cacheKey, effectiveApplication, _localCache.GetValueOrDefault(cacheKey)), sw);
        }
    }

    /// <summary>
    /// The answer an entry in memory gives. Without a server value it is the caller's default, reported as
    /// Fallback, or a pinned value would read as a cache hit. A server value kept after a failed read is
    /// stale for as long as the failure is held.
    /// </summary>
    private ConfigurationResult<T> ResolvedFromCache<T>(string key, T defaultValue, CachedValue held, Stopwatch sw)
    {
        var source = held.Value == null ? ConfigurationSource.Fallback
            : held.FromServer ? ConfigurationSource.Cache
            : ConfigurationSource.StaleCache;
        return Resolved(key, ValueOrDefault(held.Value, defaultValue), source, source != ConfigurationSource.Cache, sw);
    }

    private void StartBackgroundRefresh<T>(string key, string cacheKey, T defaultValue, TimeSpan? ttl, string effectiveApplication)
    {
        if (!_refreshInProgress.TryAdd(cacheKey, true)) return;

        _ = Task.Run(async () =>
        {
            try
            {
                var assemblyName = Assembly.GetEntryAssembly()?.GetName();
                var request = new FeatureToggleRequest
                {
                    Key = key,
                    Application = effectiveApplication,
                    Environment = _environmentName.Name,
                    Instance = null,
                    Version = $"{assemblyName?.Version}",
                    DefaultValue = $"{defaultValue}",
                    ValueType = typeof(T).Name,
                    Ttl = ttl
                };
                var complexKey = BuildKey(request);

                using var cts = new CancellationTokenSource(_options.HttpTimeout);
                using var client = GetHttpClient();
                var address = $"Api/Configuration/{complexKey}";
                var response = await client.GetAsync(address, cts.Token);

                if (!response.IsSuccessStatusCode)
                {
                    await LogNonSuccessAsync(key, response, background: true);
                    CacheFailure(cacheKey, effectiveApplication, _localCache.GetValueOrDefault(cacheKey), RetryAfterPolicy.Of(response));
                    return;
                }

                var result = await response.Content.ReadFromJsonAsync<FeatureToggleResponse>(cancellationToken: cts.Token);

                Store(cacheKey, effectiveApplication, result);
                _logger.LogInformation("Background refresh for '{Key}' completed. New value: '{Value}', ValidTo: {ValidTo}.",
                    key, result.Value, result.ValidTo);
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("Background refresh for '{Key}' timed out after {Timeout}ms.",
                    key, _options.HttpTimeout.TotalMilliseconds);
                CacheFailure(cacheKey, effectiveApplication, _localCache.GetValueOrDefault(cacheKey));
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Background refresh for '{Key}' failed: {Message}.", key, e.Message);
                CacheFailure(cacheKey, effectiveApplication, _localCache.GetValueOrDefault(cacheKey));
            }
            finally
            {
                _refreshInProgress.TryRemove(cacheKey, out _);
            }
        });
    }

    /// <summary>
    /// Makes sure the application's values have been loaded in one call. The first read for an
    /// application waits for that load, and concurrent first reads share it; later reads only start a
    /// background reload once it is due, and never wait for it.
    /// </summary>
    /// <remarks>
    /// Driven by reads rather than a hosted service, so it works in every host that reads a toggle,
    /// including WebAssembly and desktop hosts that never start hosted services. A host that reads
    /// nothing has nothing to keep fresh.
    /// </remarks>
    private async Task HotLoadAsync(string application)
    {
        if (!_options.HotLoad || Volatile.Read(ref _hotLoadUnsupported) == 1) return;

        var slot = application ?? string.Empty;
        if (_applications.TryAdd(slot, true)) SubscriptionChanged?.Invoke(this, EventArgs.Empty);

        var initial = _initialHotLoads.GetOrAdd(slot, s => new Lazy<Task>(() => LoadResolvedAsync(s)));
        if (!initial.Value.IsCompleted)
        {
            await initial.Value;
            return;
        }

        if (DateTime.UtcNow < _hotLoadDue.GetValueOrDefault(slot, DateTime.MaxValue)) return;
        if (!_hotLoadInProgress.TryAdd(slot, true)) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await LoadResolvedAsync(slot);
            }
            finally
            {
                _hotLoadInProgress.TryRemove(slot, out _);
            }
        });
    }

    /// <summary>
    /// Loads every value resolved for the application into the cache. Never throws: a failed load
    /// leaves the reads to the per-key path, schedules the next attempt and returns what went wrong.
    /// </summary>
    private async Task<string> LoadResolvedAsync(string application, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(_options.HttpTimeout);
            using var client = GetHttpClient();
            var response = await client.GetAsync(ResolvedAddress(application), cts.Token);

            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            {
                MarkHotLoadUnsupported($"{(int)response.StatusCode}");
                return HotLoadUnsupportedProblem;
            }

            if (!response.IsSuccessStatusCode)
            {
                var retryAfter = RetryAfterPolicy.Of(response);
                _logger.LogWarning("Configuration hot-load for application '{Application}' failed with {StatusCode} {ReasonPhrase}. Reading key by key until the next attempt in {RetryIn}.",
                    application, (int)response.StatusCode, response.ReasonPhrase, ScheduleHotLoadRetry(application, retryAfter));
                return $"Quilt4Net answered {(int)response.StatusCode} {response.ReasonPhrase}.";
            }

            GetResolvedConfigurationResponse result;
            try
            {
                result = await response.Content.ReadFromJsonAsync<GetResolvedConfigurationResponse>(cancellationToken: cts.Token);
            }
            catch (System.Text.Json.JsonException)
            {
                MarkHotLoadUnsupported("an answer that is not a hot-load");
                return HotLoadUnsupportedProblem;
            }

            TakeSet(application, result);

            _logger.LogInformation("Configuration hot-load loaded {Count} value(s) in {Elapsed}ms for application '{Application}'. Next load due {Due}.",
                result?.Items?.Length ?? 0, sw.ElapsedMilliseconds, application, _hotLoadDue[application]);
            return null;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Configuration hot-load for application '{Application}' timed out after {Timeout}ms. Reading key by key until the next attempt in {RetryIn}.",
                application, _options.HttpTimeout.TotalMilliseconds, ScheduleHotLoadRetry(application, null));
            return $"Quilt4Net did not answer within {_options.HttpTimeout.TotalSeconds:0} seconds.";
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Configuration hot-load for application '{Application}' failed: {Message} Reading key by key until the next attempt in {RetryIn}.",
                application, e.Message, ScheduleHotLoadRetry(application, null));
            return $"Quilt4Net could not be reached: {e.Message}";
        }
    }

    public void Apply(ConfigurationSnapshot snapshot)
    {
        var application = snapshot.Application ?? string.Empty;
        TakeSet(application, snapshot.Configuration);
        Volatile.Write(ref _hotLoadUnsupported, 0);
        _initialHotLoads.TryAdd(application, new Lazy<Task>(Task.CompletedTask));
    }

    public async Task<string> ReloadAsync(CancellationToken cancellationToken)
    {
        if (!_options.HotLoad) return $"{nameof(RemoteConfigurationOptions.HotLoad)} is switched off, so each value is read by itself when its lifetime runs out.";
        if (Volatile.Read(ref _hotLoadUnsupported) == 1) return HotLoadUnsupportedProblem;

        var problems = await Task.WhenAll(_applications.Keys.Select(x => LoadResolvedAsync(x, cancellationToken)));
        return problems.FirstOrDefault(x => x != null);
    }

    /// <summary>
    /// Takes a whole set into use, pushed or read. A value read later by the server's clock is kept, since
    /// a push can overtake an answer already on its way. A key the set no longer holds is dropped.
    /// </summary>
    private void TakeSet(string application, GetResolvedConfigurationResponse set)
    {
        var items = set?.Items ?? [];
        var changed = false;

        foreach (var item in items)
        {
            var cacheKey = BuildCacheKey(item.Key, application);
            var incoming = new CachedValue(application, item.Value, item.ValidTo, set!.ResolvedUtc, true);
            var before = _localCache.GetValueOrDefault(cacheKey);
            var after = _localCache.AddOrUpdate(cacheKey, incoming, (_, existing) => IsKeptOver(existing, incoming) ? existing : incoming);
            changed |= before?.Value != after.Value;
            _failureBackoff.Reset(cacheKey);
        }

        if (set?.ResolvedUtc is { } resolvedUtc) changed |= DropMissing(application, items, resolvedUtc);

        _failureBackoff.Reset(HotLoadBackoffKey(application));
        _hotLoadDue[application] = NextHotLoad(set?.ValidTo);
        _delivery.Received(changed);
    }

    private bool DropMissing(string application, ResolvedConfigurationItem[] items, DateTime resolvedUtc)
    {
        var present = items.Select(x => BuildCacheKey(x.Key, application)).ToHashSet();
        var dropped = false;
        foreach (var entry in _localCache)
        {
            if (entry.Value.Application != application || present.Contains(entry.Key)) continue;
            if (entry.Value is not { FromServer: true, Value: not null } || entry.Value.ResolvedUtc >= resolvedUtc) continue;
            dropped |= _localCache.TryRemove(entry);
        }

        return dropped;
    }

    private static bool IsKeptOver(CachedValue existing, CachedValue incoming)
    {
        if (existing.ResolvedUtc is { } kept && incoming.ResolvedUtc is { } offered) return kept > offered;
        return existing.FromServer && existing.ValidTo > incoming.ValidTo;
    }

    /// <summary>Whether the live connection keeps the value right, so its lifetime does not matter.</summary>
    private bool IsKeptCurrent(CachedValue cached) =>
        cached is { FromServer: true, Value: not null } && _delivery.Status.Delivery == ConfigurationDelivery.Live;

    /// <summary>Stores the answer of a single-key read, unless a later value arrived while it was on its way.</summary>
    private CachedValue Store(string cacheKey, string application, FeatureToggleResponse response)
    {
        _failureBackoff.Reset(cacheKey);
        var incoming = new CachedValue(application ?? string.Empty, response?.Value, response?.ValidTo ?? DateTime.UtcNow, response?.ResolvedUtc, true);
        return _localCache.AddOrUpdate(cacheKey, incoming, (_, existing) => existing.ResolvedUtc > incoming.ResolvedUtc ? existing : incoming);
    }

    private void MarkHotLoadUnsupported(string answer)
    {
        if (Interlocked.Exchange(ref _hotLoadUnsupported, 1) == 0)
            _logger.LogInformation("The configuration server does not offer a hot-load (it answered with {Answer}); reading key by key.", answer);
    }

    /// <summary>
    /// Sets when the hot-load is tried again: after a <c>429</c>'s <c>Retry-After</c> when there is one,
    /// which wins over the local back-off, otherwise after the next failure back-off interval.
    /// </summary>
    private TimeSpan ScheduleHotLoadRetry(string application, TimeSpan? retryAfter)
    {
        var wait = retryAfter ?? _failureBackoff.Next(HotLoadBackoffKey(application), _options.FailureCacheDuration, _options.MaxFailureCacheDuration);
        _hotLoadDue[application] = DateTime.UtcNow.Add(wait);
        return wait;
    }

    private static DateTime NextHotLoad(DateTime? validTo)
    {
        var lifetime = validTo.HasValue ? validTo.Value - DateTime.UtcNow : TimeSpan.Zero;
        if (lifetime <= TimeSpan.Zero) lifetime = UnknownHotLoadLifetime;
        return DateTime.UtcNow.Add(lifetime * HotLoadRefreshFraction);
    }

    private static string HotLoadBackoffKey(string application) => $"hot-load|{application}";

    /// <remarks>
    /// The lifetime goes as a constant-format <c>TimeSpan</c> ("c"), so a host under a culture with
    /// other separators still sends something the server can parse.
    /// </remarks>
    private string ResolvedAddress(string application)
    {
        var address = $"Api/Configuration/resolved?application={Uri.EscapeDataString(application)}&environment={Uri.EscapeDataString(_environmentName.Name ?? string.Empty)}&version={Uri.EscapeDataString(EntryVersion())}";
        var ttl = _options.Ttl;
        return ttl > TimeSpan.Zero
            ? $"{address}&ttl={Uri.EscapeDataString(ttl.Value.ToString("c", System.Globalization.CultureInfo.InvariantCulture))}"
            : address;
    }

    private static string EntryVersion() => $"{Assembly.GetEntryAssembly()?.GetName().Version}";

    /// <summary>
    /// Notes that a key was read, keeping only the latest read per key and application, and sends the
    /// pending reads in the background once the report interval has passed.
    /// </summary>
    /// <remarks>
    /// Every read is recorded, whichever way it was answered. A read the server saw itself is then
    /// reported twice, which costs nothing: the server keeps the later of the two times.
    /// </remarks>
    private void RecordUsage(string key, string application, string defaultValue, string cacheKey)
    {
        var interval = _options.UsageReportInterval;
        if (interval <= TimeSpan.Zero || Volatile.Read(ref _usageUnsupported) == 1) return;

        var now = DateTime.UtcNow;
        _usage[cacheKey] = new ConfigurationUsageItem { Key = key, Application = application ?? string.Empty, DefaultValue = defaultValue, LastUsedUtc = now };
        Interlocked.CompareExchange(ref _usageFlushDueTicks, now.Add(interval).Ticks, 0);

        if (now.Ticks < Interlocked.Read(ref _usageFlushDueTicks)) return;
        if (Interlocked.Exchange(ref _usageFlushing, 1) == 1) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await FlushUsageAsync(CancellationToken.None);
            }
            finally
            {
                Volatile.Write(ref _usageFlushing, 0);
            }
        });
    }

    /// <summary>
    /// Sends the pending reads. A batch the server did not take goes back into the pending set, unless
    /// a later read of the same key has replaced it meanwhile.
    /// </summary>
    private async Task FlushUsageAsync(CancellationToken cancellationToken)
    {
        Interlocked.Exchange(ref _usageFlushDueTicks, DateTime.UtcNow.Add(_options.UsageReportInterval).Ticks);

        var pending = DrainUsage();
        var chunks = pending.Chunk(MaxUsageItemsPerReport).ToArray();
        for (var i = 0; i < chunks.Length; i++)
        {
            if (await PostUsageAsync(chunks[i], cancellationToken)) continue;

            foreach (var item in chunks.Skip(i).SelectMany(x => x))
            {
                _usage.AddOrUpdate(BuildCacheKey(item.Key, item.Application), item, (_, existing) => existing.LastUsedUtc >= item.LastUsedUtc ? existing : item);
            }

            return;
        }
    }

    private List<ConfigurationUsageItem> DrainUsage()
    {
        var drained = new List<ConfigurationUsageItem>(_usage.Count);
        foreach (var cacheKey in _usage.Keys)
        {
            if (_usage.TryRemove(cacheKey, out var item)) drained.Add(item);
        }

        return drained;
    }

    /// <summary>Returns false when the batch should be kept and sent again.</summary>
    private async Task<bool> PostUsageAsync(ConfigurationUsageItem[] items, CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(_options.HttpTimeout);
            using var client = GetHttpClient();
            var report = new ConfigurationUsageReport { Environment = _environmentName.Name, Version = EntryVersion(), Items = items };
            var response = await client.PostAsJsonAsync("Api/Configuration/usage", report, cts.Token);

            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            {
                if (Interlocked.Exchange(ref _usageUnsupported, 1) == 0)
                    _logger.LogInformation("The configuration server does not take usage reports ({StatusCode}); no longer recording reads.", (int)response.StatusCode);
                _usage.Clear();
                return true;
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Configuration usage report of {Count} key(s) failed with {StatusCode} {ReasonPhrase}. Keeping it for the next report.",
                    items.Length, (int)response.StatusCode, response.ReasonPhrase);
                return false;
            }

            _logger.LogDebug("Configuration usage reported for {Count} key(s).", items.Length);
            return true;
        }
        catch (Exception e)
        {
            _logger.LogWarning("Configuration usage report of {Count} key(s) failed: {Message} Keeping it for the next report.", items.Length, e.Message);
            return false;
        }
    }

    /// <summary>
    /// Sends what is pending when the host stops, so a process shorter than the report interval is
    /// reported too. Bounded, because it holds up the shutdown it runs in.
    /// </summary>
    private void FlushUsageOnStop()
    {
        if (_usage.IsEmpty) return;

        try
        {
            using var cts = new CancellationTokenSource(StopFlushTimeout);
            FlushUsageAsync(cts.Token).GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            _logger.LogWarning("Configuration usage report at shutdown failed: {Message}", e.Message);
        }
    }

    private string ResolveApplication(string application)
    {
        // The convention: only null means "default — toolkit looks it up". Empty string is
        // an explicit "shared" and is forwarded as-is. A non-empty value is forwarded as-is.
        if (application != null) return application;
        return _options.Application ?? Assembly.GetEntryAssembly()?.GetName().Name;
    }

    private static string BuildCacheKey(string toggleKey, string effectiveApplication)
    {
        // "" and null both mean shared so they collapse to the same cache slot.
        return $"{toggleKey}|{effectiveApplication ?? ""}";
    }

    public async Task<ConfigurationResponse[]> GetAllAsync()
    {
        try
        {
            using var client = GetHttpClient();
            var response = await client.GetAsync("Api/Configuration");

            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                _logger.LogWarning("No configuration list: {Detail} Returning empty list.", await ForbiddenDetailAsync(response));
                return [];
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Unable to get all configuration. Response was {StatusCode} {ReasonPhrase}. Returning empty list.",
                    response.StatusCode, response.ReasonPhrase);
                return [];
            }

            // No client-side filtering: this method backs RemoteConfigurationAdmin's full-list view,
            // which is meant to surface every entry the team's API key can read. Filtering down to
            // the current app + environment hides shared (Application=null) entries and cross-app
            // entries the operator may need to manage. Callers wanting a narrower slice can apply
            // their own Where().
            return await response.Content.ReadFromJsonAsync<ConfigurationResponse[]>() ?? [];
        }
        catch (Exception e)
        {
            _logger.LogError(e, "{Message} Returning empty list.", e.Message);
            return [];
        }
    }

    public async Task DeleteAsync(string key, string application, string environment, string instance)
    {
        var requestBody = new
        {
            Key = key,
            Application = application,
            Environment = environment,
            Instance = instance,
        };

        using var client = GetHttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Delete, "Api/Configuration");
        request.Content = JsonContent.Create(requestBody);

        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        await ReloadAsync(CancellationToken.None);
    }

    public async Task SetValueAsync(string key, string application, string environment, string instance, string value)
    {
        var requestBody = new
        {
            Key = key,
            Application = application,
            Environment = environment,
            Instance = instance,
            Value = value
        };

        using var client = GetHttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, "Api/Configuration");
        request.Content = JsonContent.Create(requestBody);

        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        await ReloadAsync(CancellationToken.None);
    }

    private static T ValueOrDefault<T>(string value, T defaultValue)
    {
        if (value == null) return defaultValue;
        try
        {
            return (T)Convert.ChangeType(value, typeof(T));
        }
        catch
        {
            return defaultValue;
        }
    }

    /// <summary>
    /// Negative-cache after a failed call, for the back-off interval rather than a full cache
    /// lifetime.
    /// </summary>
    /// <remarks>
    /// This method is the whole of issue #174. It used to stamp <c>ValidTo</c> a complete TTL into
    /// the future — the last <b>successful</b> response's TTL at that, so the configured duration
    /// was unreachable for any key that had ever worked. One failed call therefore bought ten
    /// minutes of the fallback value, the next expiry landed on another failed call, and the toggle
    /// had no path back to the server's value while the fault lasted.
    /// </remarks>
    /// <summary>
    /// Logs a non-success response, distinguishing backpressure from a fault.
    /// </summary>
    /// <remarks>
    /// A <c>429</c> is the server applying backpressure — designed behaviour on both sides, not an
    /// outage — and under load it is the single most repeated line there is. Logging it at Error
    /// makes a healthy shed look like a failure and buries the errors that are real. The content
    /// client has drawn this distinction since 1.0.6; configuration had no 429 handling at all until
    /// the server began shedding per caller.
    /// <para>
    /// A <c>403</c> is a warning too, carrying the server's own sentence: the key lacks
    /// <c>config:read</c>, or the team has switched Remote configuration off - a choice, after which
    /// every read falls back to its default by design.
    /// </para>
    /// </remarks>
    private async Task LogNonSuccessAsync(string key, HttpResponseMessage response, bool background)
    {
        var what = background ? "Background refresh for" : "Unable to get feature toggle for key";

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            _logger.LogWarning("{What} '{Key}' was rate limited (429). Backing off for {RetryAfter}.",
                what, key, RetryAfterPolicy.Of(response)?.ToString() ?? "the configured failure duration");
            return;
        }

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            _logger.LogWarning("{What} '{Key}' was refused (403): {Detail} Using the default value.",
                what, key, await ForbiddenDetailAsync(response));
            return;
        }

        _logger.LogError("{What} '{Key}' failed. Response was {StatusCode} {ReasonPhrase}.",
            what, key, response.StatusCode, response.ReasonPhrase);
    }

    private static async Task<string> ForbiddenDetailAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        return ProblemResponse.DetailOf(body) ?? response.ReasonPhrase;
    }

    /// <param name="overrideDuration">
    /// A <c>429</c>'s <c>Retry-After</c>, which wins over the local back-off: the server stating when
    /// it will be ready beats any client-side guess, in both directions.
    /// </param>
    /// <returns>What the cache now holds for the key.</returns>
    private CachedValue CacheFailure(string cacheKey, string application, CachedValue stale, TimeSpan? overrideDuration = null)
    {
        var duration = overrideDuration
                       ?? _failureBackoff.Next(cacheKey, _options.FailureCacheDuration, _options.MaxFailureCacheDuration);
        var now = DateTime.UtcNow;
        var failure = new CachedValue(application ?? string.Empty, stale?.Value, now.Add(duration), stale?.ResolvedUtc, false);

        // A push can have delivered the value while the failing read was on its way.
        return _localCache.AddOrUpdate(cacheKey, failure, (_, existing) => existing.FromServer && existing.ValidTo > now ? existing : failure);
    }

    private static string BuildKey(FeatureToggleRequest request)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(request);
        var bytes = Encoding.UTF8.GetBytes(json);
        var base64 = Convert.ToBase64String(bytes);
        var payload = WebUtility.UrlEncode(base64);
        return payload;
    }

    // Factory-created named client (BaseAddress + X-API-KEY + correlation handler configured at
    // registration). Resolved via the existing IServiceProvider so no constructor change is needed.
    private HttpClient GetHttpClient()
        => _serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName);
}
