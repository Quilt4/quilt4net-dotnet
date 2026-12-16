namespace Quilt4Net.Toolkit.Features.FeatureToggle;

/// <summary>
/// Every feature toggle and configuration value of one application, pushed by the server when one of them
/// changed and when a host subscribes.
/// </summary>
/// <remarks>
/// The whole set rather than the changed key: one message then covers a change, a deleted entry and an
/// entry that became more specific, and a message that was lost is made good by the next one.
/// </remarks>
public record ConfigurationSnapshot
{
    /// <summary>The application the values are resolved for. Empty means shared, as on the single-key read.</summary>
    public required string Application { get; init; }

    /// <summary>The values, as <c>GET Api/Configuration/resolved</c> returns them.</summary>
    public required GetResolvedConfigurationResponse Configuration { get; init; }
}
