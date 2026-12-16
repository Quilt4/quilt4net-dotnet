using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Tharga.Communication.Client;
using Quilt4Net.Toolkit.Features.FeatureToggle;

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

        var registered = services.Count;
        services.AddThargaCommunicationClient(ClientName, c =>
        {
            c.ServerAddress = remote.Quilt4NetAddress;
            c.Pattern = ConfigurationHub.Path;
            c.ApiKey = remote.ApiKey;
            c.AdditionalAssemblies = [typeof(LiveConfigurationRegistration).Assembly];
        });
        RemoveUnusableHandlers(services, registered);

        services.AddSingleton<LiveConfigurationService>();
        services.AddHostedService(sp => sp.GetRequiredService<LiveConfigurationService>());
    }

    /// <summary>
    /// Takes out the library's own message handlers that the registration just added. A named client never
    /// asks for them, and the service they need is registered for the default client only, so a host that
    /// validates its container, as every host does in Development, would not start.
    /// </summary>
    /// <remarks>Only the ones added here: the application's own default client needs, and keeps, those it added.</remarks>
    private static void RemoveUnusableHandlers(IServiceCollection services, int registeredBefore)
    {
        for (var i = services.Count - 1; i >= registeredBefore; i--)
        {
            if (!services[i].IsKeyedService && services[i].ServiceType is { IsInterface: false } type && type.Assembly == typeof(ISignalRHostedService).Assembly) services.RemoveAt(i);
        }
    }

    private static RemoteConfigurationOptions RemoteOptions(IServiceCollection services) =>
        (services.LastOrDefault(x => !x.IsKeyedService && x.ServiceType == typeof(IOptions<RemoteConfigurationOptions>))?.ImplementationInstance as IOptions<RemoteConfigurationOptions>)?.Value;
}
