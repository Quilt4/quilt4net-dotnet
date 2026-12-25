using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quilt4Net.Toolkit.Features.Content;
using Quilt4Net.Toolkit.Framework;

namespace Quilt4Net.Toolkit;

public static class ContentRegistration
{
    /// <summary>
    /// Register backend usages of content from Quilt4Net.
    /// </summary>
    /// <param name="builder"></param>
    /// <param name="options"></param>
    public static void AddQuilt4NetContent(this IHostApplicationBuilder builder, Action<ContentOptions> options = null)
    {
        builder.Services.AddQuilt4NetContent(builder.Configuration, options);
    }

    /// <summary>
    /// Register backend usages of content from Quilt4Net.
    /// </summary>
    /// <param name="services"></param>
    /// <param name="configuration"></param>
    /// <param name="options"></param>
    /// <exception cref="InvalidOperationException"></exception>
    public static void AddQuilt4NetContent(this IServiceCollection services, IConfiguration configuration, Action<ContentOptions> options = null)
    {
        var apiKey = configuration?.GetSection("Quilt4Net").GetSection("ApiKey").Value;
        var address = configuration?.GetSection("Quilt4Net").GetSection("Quilt4NetAddress").Value;

        // Bind the whole section so EVERY appsettings field flows through (HttpTimeout, Ttl,
        // FailureCacheDuration, Application, StaleWhileRevalidate, …). Only ApiKey / Quilt4NetAddress
        // keep their special fallback to the top-level Quilt4Net:ApiKey / :Quilt4NetAddress (and the
        // default address). Referencing the nullable `config` (not the bound object's defaulted
        // properties) preserves the exact original precedence — incl. top-level address when no
        // Quilt4Net:Content section is present.
        var config = configuration?.GetSection("Quilt4Net:Content").Get<ContentOptions>();
        var o = config ?? new ContentOptions();
        o.ApiKey = config?.ApiKey.NullIfEmpty() ?? apiKey;
        o.Quilt4NetAddress = config?.Quilt4NetAddress.NullIfEmpty() ?? address.NullIfEmpty() ?? "https://quilt4net.com/";

        if (!Uri.TryCreate(o.Quilt4NetAddress, UriKind.Absolute, out _)) throw new InvalidOperationException($"Configuration {nameof(o.Quilt4NetAddress)} with value '{o.Quilt4NetAddress}' cannot be parsed to an absolute uri.");

        options?.Invoke(o);
        services.AddSingleton(Options.Create(o));

        services.AddTransient<ILanguageService, LanguageService>();
        services.AddTransient<IContentService, ContentService>();

        // ConnectionWrapper (LanguageSelector, ContentAdmin) probes Service.Content, so a
        // content-only host needs this too — it used to come solely from
        // AddQuilt4NetRemoteConfiguration. Singleton so the probe cache is shared process-wide;
        // TryAdd so registering both features stays a no-op the second time.
        services.TryAddSingleton<IConnectionService, ConnectionService>();

        // Named factory client: BaseAddress + X-API-KEY configured once, correlation-id forwarded
        // to Quilt4Net.Server. Replaces the previous per-call `new HttpClient()` (socket-pooling +
        // correlation propagation). Captures o directly — options are fixed at registration.
        services.AddQuilt4NetCorrelationId();
        services.AddHttpClient(RemoteContentCallService.HttpClientName, client =>
            {
                client.BaseAddress = new Uri(o.Quilt4NetAddress);
                if (!string.IsNullOrEmpty(o.ApiKey))
                {
                    // Remove-then-Add so a duplicate registration (e.g. a host calling both AddQuilt4NetContent
                    // and AddQuilt4NetBlazorContent — the latter calls AddQuilt4NetContent internally) can't send
                    // X-API-KEY twice; the server rejects a doubled header value as "Invalid API key" (401).
                    client.DefaultRequestHeaders.Remove("X-API-KEY");
                    client.DefaultRequestHeaders.Add("X-API-KEY", o.ApiKey);
                    client.DefaultRequestHeaders.Remove(Quilt4NetClient.HeaderName);
                    client.DefaultRequestHeaders.Add(Quilt4NetClient.HeaderName, Quilt4NetClient.Value);
                }
            })
            .AddQuilt4NetCorrelationId();

        services.TryAddSingleton<ContentDeliveryService>();
        services.TryAddSingleton<IContentDeliveryService>(s => s.GetRequiredService<ContentDeliveryService>());

        //NOTE: Holds cached content.
        services.AddSingleton<IRemoteContentCallService>(s =>
        {
            var env = s.GetService<IHostEnvironment>();
            var co = s.GetService<IOptions<ContentOptions>>();
            var environmentName = new Features.FeatureToggle.EnvironmentName { Name = env?.EnvironmentName ?? "Production" };
            var httpClientFactory = s.GetRequiredService<IHttpClientFactory>();
            var logger = s.GetService<ILogger<RemoteContentCallService>>();
            return new RemoteContentCallService(environmentName, co, httpClientFactory, s.GetRequiredService<ContentDeliveryService>(), logger);
        });
        services.TryAddSingleton<IContentStore>(s => (IContentStore)s.GetRequiredService<IRemoteContentCallService>());

        // The write half. Registered so a host can inject it, never called on its behalf: asserting
        // a build's strings at startup is the thing this feature exists to avoid (see
        // IContentWriteService). Stateless, so the lifetime is incidental — it matches its
        // neighbours rather than making a point.
        services.AddSingleton<Features.Content.IContentWriteService>(s =>
        {
            var env = s.GetService<IHostEnvironment>();
            var co = s.GetService<IOptions<ContentOptions>>();
            var environmentName = new Features.FeatureToggle.EnvironmentName { Name = env?.EnvironmentName ?? "Production" };
            var httpClientFactory = s.GetRequiredService<IHttpClientFactory>();
            var logger = s.GetService<ILogger<Features.Content.ContentWriteService>>();
            return new Features.Content.ContentWriteService(environmentName, co, httpClientFactory, logger);
        });

        // Same factory pattern as RemoteContentCallService — EnvironmentName isn't a globally
        // registered type, it's resolved per-component from IHostEnvironment. Singleton so the
        // reader can hold caches later (Phase 2 keeps it stateless).
        services.AddSingleton<Features.Content.Pages.IContentPageReader>(s =>
        {
            var env = s.GetService<IHostEnvironment>();
            var co = s.GetService<IOptions<ContentOptions>>();
            var environmentName = new Features.FeatureToggle.EnvironmentName { Name = env?.EnvironmentName ?? "Production" };
            var httpClientFactory = s.GetRequiredService<IHttpClientFactory>();
            var logger = s.GetService<ILogger<Features.Content.Pages.RemoteContentPageReader>>();
            return new Features.Content.Pages.RemoteContentPageReader(environmentName, co, httpClientFactory, logger);
        });

        // Release notes ride on the same registration rather than an AddQuilt4NetReleaseNotes of
        // their own: same server, same api key, same application name, same named HttpClient — a
        // second entry point would only be a second way to configure the identical connection. No
        // EnvironmentName here, because a release note has no stage: 1.2.3 is the same build
        // wherever it runs. Reading only; notes are written over REST/MCP from a release pipeline.
        services.AddSingleton<Features.ReleaseNotes.IReleaseNoteService>(s =>
        {
            var co = s.GetService<IOptions<ContentOptions>>();
            var httpClientFactory = s.GetRequiredService<IHttpClientFactory>();
            var logger = s.GetService<ILogger<Features.ReleaseNotes.RemoteReleaseNoteService>>();
            return new Features.ReleaseNotes.RemoteReleaseNoteService(co, httpClientFactory, logger);
        });

        // Documents ride on the same registration for the same reason: one connection, configured once.
        // Reading only; texts are written and published over REST/MCP with a document:manage key.
        services.AddSingleton<Features.Documents.IDocumentService>(s =>
        {
            var co = s.GetService<IOptions<ContentOptions>>();
            var httpClientFactory = s.GetRequiredService<IHttpClientFactory>();
            var logger = s.GetService<ILogger<Features.Documents.RemoteDocumentService>>();
            return new Features.Documents.RemoteDocumentService(co, httpClientFactory, logger);
        });
    }
}