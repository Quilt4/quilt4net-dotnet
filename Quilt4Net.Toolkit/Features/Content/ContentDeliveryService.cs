using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Quilt4Net.Toolkit.Features.Content;

internal sealed class ContentDeliveryService : IContentDeliveryService
{
    private readonly Lock _lock = new();
    private readonly ILogger<ContentDeliveryService> _logger;
    private ContentDeliveryStatus _status;

    public ContentDeliveryService(IOptions<ContentOptions> options, ILogger<ContentDeliveryService> logger)
    {
        _logger = logger;
        _status = new ContentDeliveryStatus
        {
            Delivery = string.IsNullOrWhiteSpace(options.Value.ApiKey) ? ContentDelivery.NoApiKey : ContentDelivery.Periodic,
            SinceUtc = DateTime.UtcNow
        };
    }

    public event EventHandler StatusChanged;
    public event EventHandler<ContentChangedEventArgs> ContentChanged;

    public ContentDeliveryStatus Status
    {
        get { lock (_lock) return _status; }
    }

    internal void Use(ContentDelivery delivery, string problem = null)
    {
        ContentDeliveryStatus previous;
        ContentDeliveryStatus current;
        lock (_lock)
        {
            previous = _status;
            current = previous with
            {
                Delivery = delivery,
                Problem = problem,
                SinceUtc = previous.Delivery == delivery ? previous.SinceUtc : DateTime.UtcNow
            };
            _status = current;
        }

        if (current == previous) return;
        if (current.Delivery != previous.Delivery)
        {
            var level = problem == null ? LogLevel.Information : LogLevel.Warning;
            _logger.Log(level, "Content delivery changed from {Previous} to {Delivery}. {Problem}", previous.Delivery, delivery, problem ?? string.Empty);
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void Received(string application, Guid languageKey, IReadOnlySet<string> changedKeys)
    {
        lock (_lock) _status = _status with { LastReceivedUtc = DateTime.UtcNow };

        StatusChanged?.Invoke(this, EventArgs.Empty);
        Changed(application, languageKey, changedKeys);
    }

    /// <summary>Tells that texts are other than before, without counting as something the server sent on its own.</summary>
    internal void Changed(string application, Guid languageKey, IReadOnlySet<string> changedKeys)
    {
        if (changedKeys.Count > 0) ContentChanged?.Invoke(this, new ContentChangedEventArgs(application, languageKey, changedKeys));
    }
}
