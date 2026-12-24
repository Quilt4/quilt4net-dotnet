namespace Quilt4Net.Toolkit.Features.Content;

/// <summary>How a content change made on Quilt4Net reaches this application.</summary>
public enum ContentDelivery
{
    /// <summary>Content is loaded again before its lifetime runs out. Used without a live connection, and while it is down.</summary>
    Periodic,

    /// <summary>The live connection is being opened for the first time. Until then content is loaded as for <see cref="Periodic"/>.</summary>
    Connecting,

    /// <summary>The server pushes every change over SignalR.</summary>
    Live,

    /// <summary>No API key is configured, so every read answers with the application's own default.</summary>
    NoApiKey
}

/// <summary>How content changes reach this application right now, for showing to an operator.</summary>
public record ContentDeliveryStatus
{
    /// <summary>The way in use.</summary>
    public required ContentDelivery Delivery { get; init; }

    /// <summary>When the application started using it.</summary>
    public required DateTime SinceUtc { get; init; }

    /// <summary>When content last arrived in one go, pushed or loaded. Null until the first time.</summary>
    public DateTime? LastReceivedUtc { get; init; }

    /// <summary>Why the server does not push, when it should. Null otherwise.</summary>
    public string Problem { get; init; }
}
