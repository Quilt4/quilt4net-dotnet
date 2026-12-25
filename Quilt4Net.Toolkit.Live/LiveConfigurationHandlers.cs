using Quilt4Net.Toolkit.Features.FeatureToggle;
using Tharga.Communication.MessageHandler;

namespace Quilt4Net.Toolkit.Live;

// The library registers every handler in this assembly for every connection, so a host with only live content
// gets these too. They take the service as a list, which is empty there.

internal sealed class ConfigurationSnapshotHandler(IEnumerable<LiveConfigurationService> live) : PostMessageHandlerBase<ConfigurationSnapshot>
{
    public override Task Handle(ConfigurationSnapshot message)
    {
        foreach (var service in live) service.Receive(message);
        return Task.CompletedTask;
    }
}

internal sealed class ConfigurationSubscriptionEndedHandler(IEnumerable<LiveConfigurationService> live) : PostMessageHandlerBase<ConfigurationSubscriptionEnded>
{
    public override Task Handle(ConfigurationSubscriptionEnded message)
    {
        foreach (var service in live) service.End(message);
        return Task.CompletedTask;
    }
}
