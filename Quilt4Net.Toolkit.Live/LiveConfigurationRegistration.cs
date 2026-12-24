using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Tharga.Communication.Client;
using Tharga.Communication.Client.Communication;

namespace Quilt4Net.Toolkit.Live;

/// <summary>Registration of live feature toggles and remote configuration.</summary>
public static class LiveConfigurationRegistration
{
    /// <summary>The name of the Tharga.Communication client, kept apart from one the application has of its own.</summary>
    internal const string ClientName = "Quilt4Net";

    /// <summary>
    /// Lets Quilt4Net push every change to feature toggles and remote configuration over SignalR, so it takes
    /// effect within seconds. While the connection is down, the values are read again at an interval.
    /// Call it after <c>AddQuilt4NetRemoteConfiguration</c>, whose address and API key it uses.
    /// </summary>
    /// <param name="builder">The host application builder.</param>
    /// <param name="options">Runs after the <c>Quilt4Net:LiveConfiguration</c> section is read.</param>
    public static void AddQuilt4NetLiveConfiguration(this IHostApplicationBuilder builder, Action<LiveConfigurationOptions> options = null)
    {
        builder.Services.AddQuilt4NetLiveConfiguration(builder.Configuration, options);
    }

    /// <inheritdoc cref="AddQuilt4NetLiveConfiguration(IHostApplicationBuilder,Action{LiveConfigurationOptions})"/>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Read for the <c>Quilt4Net:LiveConfiguration</c> section, when given.</param>
    /// <param name="options">Runs after the section is read.</param>
    /// <exception cref="InvalidOperationException">Remote configuration is not registered yet.</exception>
    public static void AddQuilt4NetLiveConfiguration(this IServiceCollection services, IConfiguration configuration, Action<LiveConfigurationOptions> options = null)
    {
        var remote = RemoteOptions(services)
                     ?? throw new InvalidOperationException("Call AddQuilt4NetRemoteConfiguration() before AddQuilt4NetLiveConfiguration(): the live connection uses its address and API key.");

        // Without a key the server refuses the connection, and the status already says that the key is missing.
        if (string.IsNullOrWhiteSpace(remote.ApiKey)) return;
        if (services.Any(x => x.ServiceType == typeof(LiveConfigurationService))) return;

        var o = configuration?.GetSection("Quilt4Net:LiveConfiguration").Get<LiveConfigurationOptions>() ?? new LiveConfigurationOptions();
        options?.Invoke(o);
        if (o.PollInterval <= TimeSpan.Zero) throw new InvalidOperationException($"{nameof(LiveConfigurationOptions)}.{nameof(o.PollInterval)} must be longer than zero.");
        services.AddSingleton(Options.Create(o));

        var connection = LiveConnection.Add(services, ClientName, remote.Quilt4NetAddress, remote.ApiKey);
        services.AddSingleton(sp => new LiveConfigurationService(
            sp.GetRequiredKeyedService<IClientCommunication>(connection),
            sp.GetRequiredKeyedService<ISignalRHostedService>(connection),
            sp.GetRequiredService<IConfigurationStore>(),
            sp.GetRequiredService<ConfigurationDeliveryService>(),
            sp.GetRequiredService<IOptions<LiveConfigurationOptions>>(),
            sp.GetRequiredService<IOptions<RemoteConfigurationOptions>>(),
            sp.GetRequiredService<ILogger<LiveConfigurationService>>()));
        services.AddHostedService(sp => sp.GetRequiredService<LiveConfigurationService>());
    }

    private static RemoteConfigurationOptions RemoteOptions(IServiceCollection services) =>
        (services.LastOrDefault(x => !x.IsKeyedService && x.ServiceType == typeof(IOptions<RemoteConfigurationOptions>))?.ImplementationInstance as IOptions<RemoteConfigurationOptions>)?.Value;
}
