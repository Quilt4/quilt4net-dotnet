namespace Quilt4Net.Toolkit.Live;

/// <summary>Options for <c>AddQuilt4NetLiveConfiguration</c>, read from <c>Quilt4Net:LiveConfiguration</c>.</summary>
public record LiveConfigurationOptions
{
    /// <summary>
    /// How often every value is read again while the SignalR connection is down. Each wait is spread by up
    /// to a fifth either way, so hosts that lost the server together do not come back together.
    /// Default is 1 minute.
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How long the first connection may take before the host starts polling. Default is 10 seconds.
    /// </summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);
}
