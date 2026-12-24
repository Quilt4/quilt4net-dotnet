using Microsoft.AspNetCore.Components;

namespace Quilt4Net.Toolkit.Blazor;

/// <summary>
/// A component that shows content. It reads the content again, and renders, when the user changes language and
/// when one of its keys is changed on Quilt4Net.
/// </summary>
public abstract class ContentComponentBase : ComponentBase, IDisposable
{
    private ContentFollower _follower;

    [Inject] private IServiceProvider ServiceProvider { get; set; }

    /// <summary>The content keys the component shows. A null is ignored.</summary>
    protected abstract IEnumerable<string> ContentKeys { get; }

    /// <summary>Reads the content for the selected language.</summary>
    protected abstract Task LoadContentAsync();

    /// <inheritdoc />
    protected override void OnInitialized() => _follower = new ContentFollower(ServiceProvider, () => ContentKeys, () => _ = InvokeAsync(ReadAgainAsync));

    /// <inheritdoc />
    protected override Task OnInitializedAsync() => LoadContentAsync();

    /// <inheritdoc />
    public virtual void Dispose()
    {
        _follower?.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task ReadAgainAsync()
    {
        await LoadContentAsync();
        StateHasChanged();
    }
}
