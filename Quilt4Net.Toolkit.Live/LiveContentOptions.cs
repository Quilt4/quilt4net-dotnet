namespace Quilt4Net.Toolkit.Live;

/// <summary>Options for <c>AddQuilt4NetLiveContent</c>, read from <c>Quilt4Net:LiveContent</c>.</summary>
public record LiveContentOptions
{
    /// <summary>
    /// How often the host asks for changes again while the server does not push them. Each wait is spread by
    /// up to a fifth either way. Content is meanwhile loaded as without a live connection.
    /// Default is 1 minute.
    /// </summary>
    public TimeSpan RetryInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How long the first connection may take before the status says that content is not live. Default is 10 seconds.
    /// </summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);
}
