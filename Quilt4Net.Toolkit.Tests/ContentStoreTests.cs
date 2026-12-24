using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Quilt4Net.Toolkit.Features.Content;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Xunit;

namespace Quilt4Net.Toolkit.Tests;

/// <summary>
/// The content in memory when the server pushes changes to it. Pushes, bulk loads and single reads arrive in
/// any order, and the one the server read last has to win.
/// </summary>
public class ContentStoreTests
{
    private const string App = "App";
    private const string Key = "Page.Title";
    private static readonly Guid Swedish = Guid.NewGuid();
    private static readonly DateTime Noon = DateTime.UtcNow.Date.AddHours(12);

    [Fact]
    public async Task A_pushed_value_is_read_without_asking_the_server()
    {
        using var host = new FakeHost();

        host.Store.Apply(Update(Noon, (Key, "pushed")));

        (await host.ReadAsync(Key)).Should().Be("pushed");
        host.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_bulk_load_that_raced_a_push_does_not_put_the_old_text_back()
    {
        using var host = new FakeHost();
        host.Bulk = () =>
        {
            host.Store.Apply(Update(Noon.AddSeconds(1), (Key, "new")));
            return All(Noon, (Key, "old"), ("Other", "other"));
        };

        await host.Remote.WarmCacheAsync(Swedish, App);

        (await host.ReadAsync(Key)).Should().Be("new");
        (await host.ReadAsync("Other")).Should().Be("other");
    }

    [Fact]
    public async Task A_bulk_load_read_after_the_push_replaces_it()
    {
        using var host = new FakeHost();
        host.Store.Apply(Update(Noon, (Key, "pushed")) with { ValidTo = DateTime.UtcNow.AddHours(5) });
        host.Bulk = () => All(Noon.AddSeconds(1), (Key, "loaded"));

        await host.Remote.WarmCacheAsync(Swedish, App);

        (await host.ReadAsync(Key)).Should().Be("loaded", "the time the server read it decides, not how long it is valid");
    }

    [Fact]
    public async Task A_single_answer_that_raced_a_push_shows_the_pushed_text()
    {
        using var host = new FakeHost();
        host.Single = () =>
        {
            host.Store.Apply(Update(Noon.AddSeconds(1), (Key, "new")));
            return One(Noon, "old");
        };

        (await host.ReadAsync(Key)).Should().Be("new");
        (await host.ReadAsync(Key)).Should().Be("new");
    }

    [Fact]
    public async Task A_failed_read_does_not_replace_a_value_pushed_meanwhile()
    {
        using var host = new FakeHost();
        host.Single = () =>
        {
            host.Store.Apply(Update(Noon, (Key, "pushed")));
            throw new HttpRequestException("The server went away.");
        };

        (await host.ReadAsync(Key)).Should().Be("pushed");
        (await host.ReadAsync(Key)).Should().Be("pushed");
    }

    [Fact]
    public async Task A_removed_key_is_asked_for_again_with_the_hosts_own_default()
    {
        using var host = new FakeHost();
        host.Store.Apply(Update(Noon, (Key, "text")));

        host.Store.Apply(Update(Noon.AddSeconds(1)) with { RemovedKeys = [Key] });

        host.Single = () => One(Noon.AddSeconds(2), "the default, stored again");
        (await host.ReadAsync(Key)).Should().Be("the default, stored again");
        (await host.ReadAsync(Key)).Should().Be("the default, stored again");
        host.Calls.Should().ContainSingle("the new answer is kept");
    }

    [Fact]
    public async Task A_bulk_load_that_raced_a_removal_does_not_bring_the_key_back()
    {
        using var host = new FakeHost();
        host.Store.Apply(Update(Noon, (Key, "text")));
        host.Bulk = () =>
        {
            host.Store.Apply(Update(Noon.AddSeconds(2)) with { RemovedKeys = [Key] });
            return All(Noon.AddSeconds(1), (Key, "text"));
        };

        await host.Remote.WarmCacheAsync(Swedish, App);

        host.Remote.GetCachedEntries().Should().BeEmpty();
    }

    [Fact]
    public async Task A_removal_older_than_the_value_held_is_ignored()
    {
        using var host = new FakeHost();
        host.Store.Apply(Update(Noon.AddSeconds(1), (Key, "text")));

        host.Store.Apply(Update(Noon) with { RemovedKeys = [Key] });

        (await host.ReadAsync(Key)).Should().Be("text");
    }

    [Fact]
    public async Task A_key_that_a_later_bulk_load_no_longer_has_is_dropped_in_that_set_only()
    {
        using var host = new FakeHost();
        host.Store.Apply(Update(Noon, (Key, "text"), ("Stays", "stays")));
        host.Store.Apply(Update(Noon, (Key, "default language")) with { LanguageKey = Guid.Empty });
        host.Bulk = () => All(Noon.AddSeconds(1), ("Stays", "stays"));

        await host.Remote.WarmCacheAsync(Swedish, App);

        host.Remote.GetCachedEntries().Select(x => (x.Key, x.LanguageKey)).Should().BeEquivalentTo([("Stays", Swedish), (Key, Guid.Empty)]);
    }

    [Fact]
    public async Task A_bulk_load_from_a_server_that_says_no_time_drops_nothing()
    {
        using var host = new FakeHost();
        host.Store.Apply(Update(Noon, (Key, "text")));
        host.Bulk = () => All(null, ("Other", "other"));

        await host.Remote.WarmCacheAsync(Swedish, App);

        (await host.ReadAsync(Key)).Should().Be("text");
    }

    [Fact]
    public async Task The_subscription_names_what_was_read_and_changes_once_for_each()
    {
        using var host = new FakeHost();
        var changes = 0;
        host.Store.SubscriptionChanged += (_, _) => changes++;
        host.Store.Subscription.Sets.Should().BeEmpty();

        await host.Remote.WarmCacheAsync(Swedish, App);
        await host.ReadAsync(Key);
        await host.ReadAsync("Other");
        await host.Remote.GetContentAsync(Key, "default", Guid.Empty, ContentFormat.String, string.Empty);
        await host.Remote.GetContentAsync(Key, "default", Language.KeyLanguageKey, ContentFormat.String, App);

        host.Store.Subscription.Environment.Should().Be(Environments.Production);
        host.Store.Subscription.Sets.Should().BeEquivalentTo([new ContentSet { Application = App, LanguageKey = Swedish }, new ContentSet { Application = "", LanguageKey = Guid.Empty }]);
        changes.Should().Be(2);
    }

    [Fact]
    public async Task Only_a_set_loaded_before_its_changes_were_pushed_is_loaded_again()
    {
        using var host = new FakeHost();
        host.Bulk = () => All(Noon, (Key, "text"));
        await host.Remote.WarmCacheAsync(Swedish, App);
        host.Calls.Clear();

        (await host.Store.ReloadAsync([Started(App, Swedish, Noon)], TestContext.Current.CancellationToken)).Should().BeNull();
        host.Calls.Should().BeEmpty("the load already had every change up to then");

        (await host.Store.ReloadAsync([Started(App, Swedish, Noon.AddSeconds(1))], TestContext.Current.CancellationToken)).Should().BeNull();
        host.Calls.Should().ContainSingle().Which.Should().Contain("/all/");
    }

    [Fact]
    public async Task A_load_already_on_its_way_is_waited_for_instead_of_loading_twice()
    {
        using var host = new FakeHost();
        host.Bulk = () => All(Noon.AddSeconds(1), (Key, "text"));
        host.Gate = new TaskCompletionSource();
        var load = host.Remote.WarmCacheAsync(Swedish, App);

        var reload = host.Store.ReloadAsync([Started(App, Swedish, Noon)], TestContext.Current.CancellationToken);
        host.Gate.SetResult();
        await Task.WhenAll(load, reload);

        host.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task A_reload_that_fails_says_why()
    {
        using var host = new FakeHost();
        host.Bulk = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        var problem = await host.Store.ReloadAsync([Started(App, Swedish, Noon)], TestContext.Current.CancellationToken);

        problem.Should().Contain("500");
    }

    [Fact]
    public async Task Shared_content_has_no_bulk_load_so_a_reload_reads_each_key_again()
    {
        using var host = new FakeHost(o => o.StaleWhileRevalidate = false);
        host.Store.Apply(Update(Noon, (Key, "old")) with { Application = "" });
        host.Single = () => One(Noon.AddSeconds(1), "new");

        await host.Store.ReloadAsync([Started("", Swedish, Noon.AddSeconds(1))], TestContext.Current.CancellationToken);

        (await host.Remote.GetContentAsync(Key, "default", Swedish, ContentFormat.String, "")).Value.Should().Be("new");
    }

    [Fact]
    public void The_keys_whose_text_changed_are_announced()
    {
        using var host = new FakeHost();
        host.Store.Apply(Update(Noon, (Key, "one"), ("Same", "same"), ("Gone", "gone")));
        var announced = new List<ContentChangedEventArgs>();
        host.Delivery.ContentChanged += (_, e) => announced.Add(e);

        host.Store.Apply(Update(Noon.AddSeconds(1), (Key, "two"), ("Same", "same"), ("New", "new")) with { RemovedKeys = ["Gone", "Never held"] });
        host.Store.Apply(Update(Noon.AddSeconds(2), (Key, "two")));

        var change = announced.Should().ContainSingle().Which;
        change.Keys.Should().BeEquivalentTo(Key, "New", "Gone");
        change.LanguageKey.Should().Be(Swedish);
        change.Application.Should().Be(App);
        host.Delivery.Status.LastReceivedUtc.Should().NotBeNull();
    }

    [Theory]
    [InlineData("test-key", ContentDelivery.Periodic)]
    [InlineData("", ContentDelivery.NoApiKey)]
    public void Without_a_live_connection_the_status_says_how_content_is_loaded(string apiKey, ContentDelivery expected)
    {
        using var host = new FakeHost(o => o.ApiKey = apiKey);

        host.Delivery.Status.Delivery.Should().Be(expected);
        host.Delivery.Status.Problem.Should().BeNull();
    }

    private static ContentUpdate Update(DateTime resolvedUtc, params (string Key, string Value)[] items) => new()
    {
        Application = App,
        LanguageKey = Swedish,
        Items = Items(items),
        ValidTo = DateTime.UtcNow.AddMinutes(10),
        ResolvedUtc = resolvedUtc
    };

    private static ContentSetStarted Started(string application, Guid languageKey, DateTime sinceUtc) => new() { Application = application, LanguageKey = languageKey, SinceUtc = sinceUtc };

    private static HttpResponseMessage All(DateTime? resolvedUtc, params (string Key, string Value)[] items) =>
        Ok(new GetAllContentResponse { Items = Items(items), ValidTo = DateTime.UtcNow.AddMinutes(10), ResolvedUtc = resolvedUtc });

    private static HttpResponseMessage One(DateTime? resolvedUtc, string value) =>
        Ok(new GetContentResponse { Value = value, ValidTo = DateTime.UtcNow.AddMinutes(10), ResolvedUtc = resolvedUtc });

    private static HttpResponseMessage Ok<T>(T body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };

    private static ContentItem[] Items((string Key, string Value)[] items) => items.Select(x => new ContentItem { Key = x.Key, Value = x.Value }).ToArray();

    private sealed class FakeHost : HttpMessageHandler
    {
        private readonly IHost _host;

        public FakeHost(Action<ContentOptions> configure = null)
        {
            _host = Host.CreateDefaultBuilder()
                .UseEnvironment(Environments.Production)
                .ConfigureServices(services =>
                {
                    services.AddQuilt4NetContent(null, o =>
                    {
                        o.ApiKey = "test-key";
                        o.BatchWindow = TimeSpan.Zero;
                        o.MaterializationWait = TimeSpan.Zero;
                        configure?.Invoke(o);
                    });
                    services.AddHttpClient(RemoteContentCallService.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => this);
                    services.AddLogging(x => x.ClearProviders());
                })
                .Build();
        }

        public Func<HttpResponseMessage> Bulk { get; set; } = () => All(null);
        public Func<HttpResponseMessage> Single { get; set; } = () => One(null, "from the server");
        public TaskCompletionSource Gate { get; set; }
        public ConcurrentQueue<string> Calls { get; } = new();
        public IRemoteContentCallService Remote => _host.Services.GetRequiredService<IRemoteContentCallService>();
        public IContentStore Store => _host.Services.GetRequiredService<IContentStore>();
        public IContentDeliveryService Delivery => _host.Services.GetRequiredService<IContentDeliveryService>();

        public async Task<string> ReadAsync(string key) => (await Remote.GetContentAsync(key, "default", Swedish, ContentFormat.String, App)).Value;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Calls.Enqueue(path);
            if (Gate != null) await Gate.Task;
            return path.Contains("/all/") ? Bulk() : Single();
        }
    }
}
