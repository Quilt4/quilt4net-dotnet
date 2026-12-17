namespace Quilt4Net.Toolkit.Features.FeatureToggle;

/// <summary>
/// Says how changes to feature toggles and configuration reach this application, and when some arrived.
/// Registered by <c>AddQuilt4NetRemoteConfiguration</c>.
/// </summary>
public interface IConfigurationDeliveryService
{
    /// <summary>How changes reach the application right now.</summary>
    ConfigurationDeliveryStatus Status { get; }

    /// <summary>Raised when <see cref="Status"/> changes. May be raised on any thread.</summary>
    event EventHandler StatusChanged;

    /// <summary>
    /// Raised when values arrived and at least one differs from before, so a page that shows them can
    /// render again. May be raised on any thread.
    /// </summary>
    event EventHandler ValuesChanged;
}
