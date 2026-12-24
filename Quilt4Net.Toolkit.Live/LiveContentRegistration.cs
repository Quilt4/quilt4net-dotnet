using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quilt4Net.Toolkit.Features.Content;
using Tharga.Communication.Client;
using Tharga.Communication.Client.Communication;

namespace Quilt4Net.Toolkit.Live;

/// <summary>Registration of live content.</summary>
public static class LiveContentRegistration
{
    internal const string ClientName = "Quilt4Net.Content";

    /// <summary>
    /// Lets Quilt4Net push every content change over SignalR, for the languages the application has loaded, so
    /// it shows within seconds. While the connection is down, content is loaded as without this call.
    /// Call it after <c>AddQuilt4NetContent</c> or <c>AddQuilt4NetBlazorContent</c>, whose address and API key it uses.
    /// </summary>
    /// <remarks>Shares the connection of <c>AddQuilt4NetLiveConfiguration</c> when both use the same address and API key.</remarks>
    /// <param name="builder">The host application builder.</param>
    /// <param name="options">Runs after the <c>Quilt4Net:LiveContent</c> section is read.</param>
    public static void AddQuilt4NetLiveContent(this IHostApplicationBuilder builder, Action<LiveContentOptions> options = null)
    {
        builder.Services.AddQuilt4NetLiveContent(builder.Configuration, options);
    }

    /// <inheritdoc cref="AddQuilt4NetLiveContent(IHostApplicationBuilder,Action{LiveContentOptions})"/>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Read for the <c>Quilt4Net:LiveContent</c> section, when given.</param>
    /// <param name="options">Runs after the section is read.</param>
    /// <exception cref="InvalidOperationException">Content is not registered yet.</exception>
    public static void AddQuilt4NetLiveContent(this IServiceCollection services, IConfiguration configuration, Action<LiveContentOptions> options = null)
    {
        var content = ContentOptions(services)
                      ?? throw new InvalidOperationException("Call AddQuilt4NetContent() or AddQuilt4NetBlazorContent() before AddQuilt4NetLiveContent(): the live connection uses its address and API key.");

        // Without a key the server refuses the connection, and the status already says that the key is missing.
        if (string.IsNullOrWhiteSpace(content.ApiKey)) return;
        if (services.Any(x => x.ServiceType == typeof(LiveContentService))) return;

        var o = configuration?.GetSection("Quilt4Net:LiveContent").Get<LiveContentOptions>() ?? new LiveContentOptions();
        options?.Invoke(o);
        if (o.RetryInterval <= TimeSpan.Zero) throw new InvalidOperationException($"{nameof(LiveContentOptions)}.{nameof(o.RetryInterval)} must be longer than zero.");
        services.AddSingleton(Options.Create(o));

        var connection = LiveConnection.Add(services, ClientName, content.Quilt4NetAddress, content.ApiKey);
        services.AddSingleton(sp => new LiveContentService(
            sp.GetRequiredKeyedService<IClientCommunication>(connection),
            sp.GetRequiredKeyedService<ISignalRHostedService>(connection),
            sp.GetRequiredService<IContentStore>(),
            sp.GetRequiredService<ContentDeliveryService>(),
            sp.GetRequiredService<IOptions<LiveContentOptions>>(),
            sp.GetRequiredService<IOptions<ContentOptions>>(),
            sp.GetRequiredService<ILogger<LiveContentService>>()));
        services.AddHostedService(sp => sp.GetRequiredService<LiveContentService>());
    }

    private static ContentOptions ContentOptions(IServiceCollection services) =>
        (services.LastOrDefault(x => !x.IsKeyedService && x.ServiceType == typeof(IOptions<ContentOptions>))?.ImplementationInstance as IOptions<ContentOptions>)?.Value;
}
