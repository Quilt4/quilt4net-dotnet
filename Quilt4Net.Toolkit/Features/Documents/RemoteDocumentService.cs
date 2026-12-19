using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quilt4Net.Toolkit.Framework;

namespace Quilt4Net.Toolkit.Features.Documents;

/// <summary>
/// HTTP wire for <see cref="IDocumentService"/>. Reuses the named HttpClient, API key and application
/// name that content reads already use: one connection to Quilt4Net.Server, configured once.
/// </summary>
/// <remarks>
/// Degrades quietly, like the release-note reader: a 404 is "no such document", a 403 (the key lacks
/// <c>document:read</c>, or the team has switched Documentation off) is a warning carrying the server's
/// sentence, and anything else is logged as an error. None of it is thrown into a page.
/// </remarks>
internal sealed class RemoteDocumentService : IDocumentService
{
    private readonly ContentOptions _contentOptions;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<RemoteDocumentService> _logger;

    public RemoteDocumentService(IOptions<ContentOptions> contentOptions, IHttpClientFactory httpClientFactory, ILogger<RemoteDocumentService> logger)
    {
        _contentOptions = contentOptions.Value;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<DocumentDto> GetLatestAsync(string name, string language = null, string application = null, CancellationToken cancellationToken = default)
    {
        if (!HasApiKey() || !IsValidName(name)) return null;

        return await GetAsync<DocumentDto>($"Api/Document/{name}?{Application(application)}{Language(language)}", $"document '{name}'", cancellationToken);
    }

    public async Task<DocumentDto> GetVersionAsync(string name, string version, string language = null, string application = null, CancellationToken cancellationToken = default)
    {
        if (!HasApiKey() || !IsValidName(name)) return null;

        if (!DocumentNames.IsValidVersion(version))
        {
            _logger?.LogWarning("Document '{Name}' requested in version '{Version}', which is not a valid version. No request was made.", name, version);
            return null;
        }

        return await GetAsync<DocumentDto>($"Api/Document/{name}/versions/{Uri.EscapeDataString(version)}?{Application(application)}{Language(language)}", $"document '{name}' version '{version}'", cancellationToken);
    }

    public async Task<IReadOnlyList<DocumentVersionDto>> GetVersionsAsync(string name, string application = null, CancellationToken cancellationToken = default)
    {
        if (!HasApiKey() || !IsValidName(name)) return [];

        return await GetAsync<DocumentVersionDto[]>($"Api/Document/{name}/versions?{Application(application)}", $"the versions of document '{name}'", cancellationToken) ?? [];
    }

    public async Task<IReadOnlyList<DocumentSummaryDto>> GetDocumentsAsync(string application = null, CancellationToken cancellationToken = default)
    {
        if (!HasApiKey()) return [];

        return await GetAsync<DocumentSummaryDto[]>($"Api/Document?{Application(application)}", "the application's documents", cancellationToken) ?? [];
    }

    private string Application(string application)
        => $"application={WebUtility.UrlEncode(application ?? _contentOptions.Application ?? Assembly.GetEntryAssembly()?.GetName()?.Name)}";

    private static string Language(string language)
        => string.IsNullOrWhiteSpace(language) ? string.Empty : $"&language={WebUtility.UrlEncode(language.Trim())}";

    private bool IsValidName(string name)
    {
        if (DocumentNames.IsValidName(name)) return true;

        // Logged louder than "not found": a name the server can never hold is a caller bug ("TOC", "terms
        // and conditions"), and returning nothing for it looks exactly like a document not published yet.
        _logger?.LogWarning("Document '{Name}' requested, which is not a valid document name (lower-case letters, digits and hyphens). No request was made.", name);
        return false;
    }

    private async Task<T> GetAsync<T>(string route, string what, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(_contentOptions.HttpTimeout);
            using var client = _httpClientFactory.CreateClient(Features.Content.RemoteContentCallService.HttpClientName);

            var response = await client.GetAsync(route, cts.Token);

            if (response.StatusCode == HttpStatusCode.NotFound) return null;

            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                var detail = ProblemResponse.DetailOf(await response.Content.ReadAsStringAsync(cts.Token)) ?? response.ReasonPhrase;
                _logger?.LogWarning("No {What}: {Detail}", what, detail);
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger?.LogError("Failed to fetch {What}. Response was {StatusCode} {ReasonPhrase}.", what, response.StatusCode, response.ReasonPhrase);
                return null;
            }

            return await response.Content.ReadFromJsonAsync<T>(cancellationToken: cts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger?.LogWarning("HTTP request timed out fetching {What} after {Timeout}ms.", what, _contentOptions.HttpTimeout.TotalMilliseconds);
            return null;
        }
        catch (Exception e)
        {
            _logger?.LogError(e, "{Message} No document was read.", e.Message);
            return null;
        }
    }

    private bool HasApiKey()
    {
        if (!string.IsNullOrEmpty(_contentOptions.ApiKey)) return true;

        _logger?.LogDebug("No Quilt4Net api key is configured, so no document was requested.");
        return false;
    }
}
