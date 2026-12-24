using Microsoft.Extensions.DependencyInjection;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Tharga.Communication.Client;

namespace Quilt4Net.Toolkit.Live;

/// <summary>
/// The SignalR connections to Quilt4Net. Configuration and content share one when they use the same address
/// and API key; the key is checked when the connection opens, so another key needs a connection of its own.
/// </summary>
internal sealed record LiveConnection(string Name, string Address, string ApiKey)
{
    /// <summary>Adds the connection, or finds the one already there, and returns its Tharga.Communication client name.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="name">The name to use when a new connection is needed, kept apart from a client the application has of its own.</param>
    /// <param name="address">The Quilt4Net address.</param>
    /// <param name="apiKey">The API key.</param>
    public static string Add(IServiceCollection services, string name, string address, string apiKey)
    {
        var existing = services
            .Where(x => x.ServiceType == typeof(LiveConnection))
            .Select(x => (LiveConnection)x.ImplementationInstance)
            .FirstOrDefault(x => x.ApiKey == apiKey && Uri.Compare(new Uri(x.Address), new Uri(address), UriComponents.HttpRequestUrl, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0);
        if (existing != null) return existing.Name;

        services.AddSingleton(new LiveConnection(name, address, apiKey));

        var registered = services.Count;
        services.AddThargaCommunicationClient(name, c =>
        {
            c.ServerAddress = address;
            c.Pattern = ConfigurationHub.Path;
            c.ApiKey = apiKey;
            c.AdditionalAssemblies = [typeof(LiveConnection).Assembly];
        });
        RemoveUnusableHandlers(services, registered);

        return name;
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
}
