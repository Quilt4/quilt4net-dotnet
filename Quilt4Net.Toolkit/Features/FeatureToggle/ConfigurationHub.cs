namespace Quilt4Net.Toolkit.Features.FeatureToggle;

/// <summary>Where the Quilt4Net server takes the connection that pushes configuration changes.</summary>
public static class ConfigurationHub
{
    /// <summary>The path of the SignalR hub, relative to the Quilt4Net address.</summary>
    public const string Path = "hub/toolkit";
}
