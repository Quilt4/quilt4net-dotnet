using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Quilt4Net.Toolkit.Framework;

namespace Quilt4Net.Toolkit;

public static class RemoteConfigurationRegistration
{
    /// <summary>
    /// Register backend usages of remote configuration and feature toggles from Quilt4Net.
    /// </summary>
    /// <param name="builder"></param>
    /// <param name="options"></param>
    public static void AddQuilt4NetRemoteConfiguration(this IHostApplicationBuilder builder, Action<RemoteConfigurationOptions> options = null)
    {
        builder.Services.AddQuilt4NetRemoteConfiguration(builder.Configuration, options);
    }

    /// <summary>
    /// Register backend usages of remote configuration and feature toggles from Quilt4Net.
    /// </summary>
    /// <param name="services"></param>
    /// <param name="configuration"></param>
    /// <param name="options"></param>
    /// <exception cref="InvalidOperationException"></exception>
    public static void AddQuilt4NetRemoteConfiguration(this IServiceCollection services, IConfiguration configuration, Action<RemoteConfigurationOptions> options = null)
    {
        var apiKey = configuration?.GetSection("Quilt4Net").GetSection("ApiKey").Value;
        var address = configuration?.GetSection("Quilt4Net").GetSection("Quilt4NetAddress").Value;

        // Bind the whole section so EVERY appsettings field flows through (HttpTimeout, Ttl,
        // Application, StaleWhileRevalidate, …). Only ApiKey / Quilt4NetAddress keep their special
        // fallback to the top-level Quilt4Net:ApiKey / :Quilt4NetAddress. Reference the nullable
        // `config` (not the bound object's defaulted Quilt4NetAddress) to preserve original precedence.
        var config = configuration?.GetSection("Quilt4Net:RemoteConfiguration").Get<RemoteConfigurationOptions>();
        var o = config ?? new RemoteConfigurationOptions();
        o.ApiKey = config?.ApiKey ?? apiKey;
        o.Quilt4NetAddress = config?.Quilt4NetAddress ?? address ?? "https://quilt4net.com/";

        if (!Uri.TryCreate(o.Quilt4NetAddress, UriKind.Absolute, out _)) throw new InvalidOperationException($"Configuration {nameof(o.Quilt4NetAddress)} with value '{o.Quilt4NetAddress}' cannot be parsed to an absolute uri.");

        options?.Invoke(o);
        services.AddSingleton(Options.Create(o));

        // Named factory client: BaseAddress + X-API-KEY once, correlation-id forwarded to
        // Quilt4Net.Server. Replaces the previous per-call `new HttpClient()`.
        services.AddQuilt4NetCorrelationId();
        services.AddHttpClient(Features.FeatureToggle.RemoteConfigCallService.HttpClientName, client =>
            {
                client.BaseAddress = new Uri(o.Quilt4NetAddress);
                if (!string.IsNullOrEmpty(o.ApiKey))
                {
                    // Remove-then-Add so a duplicate registration can't send X-API-KEY twice; the server
                    // rejects a doubled header value as "Invalid API key" (401). (Idempotent across reruns.)
                    client.DefaultRequestHeaders.Remove("X-API-KEY");
                    client.DefaultRequestHeaders.Add("X-API-KEY", o.ApiKey);
                    client.DefaultRequestHeaders.Remove(Quilt4NetClient.HeaderName);
                    client.DefaultRequestHeaders.Add(Quilt4NetClient.HeaderName, Quilt4NetClient.Value);
                }
            })
            .AddQuilt4NetCorrelationId();

        services.AddSingleton<ConfigurationDeliveryService>();
        services.AddSingleton<IConfigurationDeliveryService>(s => s.GetRequiredService<ConfigurationDeliveryService>());

        //NOTE: Holds cached content.
        services.AddSingleton<IRemoteConfigCallService>(s =>
        {
            var env = s.GetService<IHostEnvironment>();
            var ro = s.GetService<IOptions<RemoteConfigurationOptions>>();
            var environmentName = new Features.FeatureToggle.EnvironmentName { Name = env.EnvironmentName };
            var logger = s.GetService<ILogger<RemoteConfigCallService>>();
            return new RemoteConfigCallService(s, environmentName, ro, s.GetRequiredService<ConfigurationDeliveryService>(), logger);
        });
        services.AddSingleton<IConfigurationStore>(s => (IConfigurationStore)s.GetRequiredService<IRemoteConfigCallService>());
        services.AddTransient<IFeatureToggleService, FeatureToggleService>();
        services.AddTransient<IRemoteConfigurationService, RemoteConfigurationService>();
        // Singleton, and TryAdd because AddQuilt4NetContent registers the same service: the probe
        // cache is only worth having if every caller shares it (#156). As a transient the cache
        // died with each injected copy, so the connectivity probe ran once per component per
        // circuit rather than once per process.
        services.TryAddSingleton<IConnectionService, ConnectionService>();
    }
}