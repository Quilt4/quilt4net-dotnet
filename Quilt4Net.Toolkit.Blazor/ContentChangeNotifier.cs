using Quilt4Net.Toolkit.Features.Content;

namespace Quilt4Net.Toolkit.Blazor;

/// <summary>
/// Passes changed content on to the components of one circuit, so the application-wide
/// <see cref="IContentDeliveryService"/> has one listener for each open page and not one for each text on it.
/// </summary>
internal sealed class ContentChangeNotifier : IDisposable
{
    private readonly IContentDeliveryService _delivery;

    public ContentChangeNotifier(IContentDeliveryService delivery)
    {
        _delivery = delivery;
        _delivery.ContentChanged += OnContentChanged;
    }

    public event EventHandler<ContentChangedEventArgs> ContentChanged;

    public void Dispose() => _delivery.ContentChanged -= OnContentChanged;

    private void OnContentChanged(object sender, ContentChangedEventArgs e) => ContentChanged?.Invoke(this, e);
}
