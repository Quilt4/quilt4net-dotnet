using Quilt4Net.Toolkit.Features.FeatureToggle;
using Tharga.Communication.MessageHandler;

namespace Quilt4Net.Toolkit.Live;

internal sealed class ConfigurationSnapshotHandler(LiveConfigurationService live) : PostMessageHandlerBase<ConfigurationSnapshot>
{
    public override Task Handle(ConfigurationSnapshot message)
    {
        live.Receive(message);
        return Task.CompletedTask;
    }
}

internal sealed class ConfigurationSubscriptionEndedHandler(LiveConfigurationService live) : PostMessageHandlerBase<ConfigurationSubscriptionEnded>
{
    public override Task Handle(ConfigurationSubscriptionEnded message)
    {
        live.End(message);
        return Task.CompletedTask;
    }
}
