using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Quilt4Net.Toolkit.Features.FeatureToggle;

internal sealed class ConfigurationDeliveryService : IConfigurationDeliveryService
{
    private readonly Lock _lock = new();
    private readonly ILogger<ConfigurationDeliveryService> _logger;
    private ConfigurationDeliveryStatus _status;

    public ConfigurationDeliveryService(IOptions<RemoteConfigurationOptions> options, ILogger<ConfigurationDeliveryService> logger)
    {
        _logger = logger;
        _status = new ConfigurationDeliveryStatus
        {
            Delivery = string.IsNullOrWhiteSpace(options.Value.ApiKey) ? ConfigurationDelivery.NoApiKey : ConfigurationDelivery.OnRead,
            SinceUtc = DateTime.UtcNow
        };
    }

    public event EventHandler StatusChanged;
    public event EventHandler ValuesChanged;

    public ConfigurationDeliveryStatus Status
    {
        get { lock (_lock) return _status; }
    }

    internal void Use(ConfigurationDelivery delivery, string problem = null, TimeSpan? pollInterval = null)
    {
        ConfigurationDeliveryStatus previous;
        ConfigurationDeliveryStatus current;
        lock (_lock)
        {
            previous = _status;
            current = previous with
            {
                Delivery = delivery,
                Problem = problem,
                PollInterval = pollInterval,
                SinceUtc = previous.Delivery == delivery ? previous.SinceUtc : DateTime.UtcNow
            };
            _status = current;
        }

        if (current == previous) return;
        if (current.Delivery != previous.Delivery)
        {
            var level = delivery == ConfigurationDelivery.Polling ? LogLevel.Warning : LogLevel.Information;
            _logger.Log(level, "Configuration delivery changed from {Previous} to {Delivery}. {Problem}", previous.Delivery, delivery, problem ?? string.Empty);
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void Received(bool changed)
    {
        lock (_lock) _status = _status with { LastReceivedUtc = DateTime.UtcNow };

        StatusChanged?.Invoke(this, EventArgs.Empty);
        if (changed) ValuesChanged?.Invoke(this, EventArgs.Empty);
    }
}
