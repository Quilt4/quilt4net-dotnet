using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Quilt4Net.Toolkit.Blazor;

/// <summary>
/// A component that shows content. It reads the content again, and renders, when the user changes language and
/// when one of its keys is changed on Quilt4Net. The first read waits until the selected language is known.
/// </summary>
public abstract class ContentComponentBase : ComponentBase, IDisposable
{
    private ContentFollower _follower;
    private bool _reading;

    [Inject] private IServiceProvider ServiceProvider { get; set; }

    /// <summary>The content keys the component shows. A null is ignored.</summary>
    protected abstract IEnumerable<string> ContentKeys { get; }

    /// <summary>Reads the content for the selected language.</summary>
    protected abstract Task LoadContentAsync();

    /// <inheritdoc />
    protected override void OnInitialized() => _follower = new ContentFollower(ServiceProvider, () => ContentKeys, () => _ = InvokeAsync(ReadAgainAsync));

    /// <inheritdoc />
    protected override async Task OnInitializedAsync()
    {
        await ServiceProvider.GetRequiredService<ILanguageStateService>().WaitUntilSettledAsync();
        _reading = true;
        await LoadContentAsync();
    }

    /// <inheritdoc />
    public virtual void Dispose()
    {
        _follower?.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task ReadAgainAsync()
    {
        // The first read is still to come, and it reads the language that is selected by then.
        if (!_reading) return;

        await LoadContentAsync();
        StateHasChanged();
    }
}
