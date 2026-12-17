namespace Quilt4Net.Toolkit.Features.FeatureToggle;

/// <summary>How a change made on Quilt4Net reaches this application.</summary>
public enum ConfigurationDelivery
{
    /// <summary>A value is read again when its lifetime runs out. No live connection is set up.</summary>
    OnRead,

    /// <summary>The live connection is being opened for the first time.</summary>
    Connecting,

    /// <summary>The server pushes every change over SignalR.</summary>
    Live,

    /// <summary>The live connection is down, so every value is read again at an interval.</summary>
    Polling,

    /// <summary>No API key is configured, so every read answers with the application's own default.</summary>
    NoApiKey
}

/// <summary>How changes reach this application right now, for showing to an operator.</summary>
public record ConfigurationDeliveryStatus
{
    /// <summary>The way in use.</summary>
    public required ConfigurationDelivery Delivery { get; init; }

    /// <summary>When the application started using it.</summary>
    public required DateTime SinceUtc { get; init; }

    /// <summary>When values last arrived, pushed or read. Null until the first time.</summary>
    public DateTime? LastReceivedUtc { get; init; }

    /// <summary>The interval between reads while <see cref="ConfigurationDelivery.Polling"/>.</summary>
    public TimeSpan? PollInterval { get; init; }

    /// <summary>Why the server does not push, when it should. Null otherwise.</summary>
    public string Problem { get; init; }
}
