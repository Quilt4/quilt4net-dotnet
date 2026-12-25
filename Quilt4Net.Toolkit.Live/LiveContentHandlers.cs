using Quilt4Net.Toolkit.Features.Content;
using Tharga.Communication.MessageHandler;

namespace Quilt4Net.Toolkit.Live;

internal sealed class ContentSubscriptionStartedHandler(IEnumerable<LiveContentService> live) : PostMessageHandlerBase<ContentSubscriptionStarted>
{
    public override Task Handle(ContentSubscriptionStarted message)
    {
        foreach (var service in live) service.Start(message);
        return Task.CompletedTask;
    }
}

internal sealed class ContentUpdateHandler(IEnumerable<LiveContentService> live) : PostMessageHandlerBase<ContentUpdate>
{
    public override Task Handle(ContentUpdate message)
    {
        foreach (var service in live) service.Receive(message);
        return Task.CompletedTask;
    }
}

internal sealed class ContentReloadHandler(IEnumerable<LiveContentService> live) : PostMessageHandlerBase<ContentReload>
{
    public override Task Handle(ContentReload message)
    {
        foreach (var service in live) service.Reload(message);
        return Task.CompletedTask;
    }
}

internal sealed class ContentSubscriptionEndedHandler(IEnumerable<LiveContentService> live) : PostMessageHandlerBase<ContentSubscriptionEnded>
{
    public override Task Handle(ContentSubscriptionEnded message)
    {
        foreach (var service in live) service.End(message);
        return Task.CompletedTask;
    }
}
