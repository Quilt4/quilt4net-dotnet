# Quilt4Net.Toolkit.Live

Live feature toggles, remote configuration and content for ASP.NET Core hosts. [Quilt4Net](https://quilt4net.com) pushes every change over SignalR, so it takes effect within seconds instead of when a value's lifetime runs out. While the connection is down, the host loads over HTTP.

## Get started

Install the NuGet package [Quilt4Net.Toolkit.Live](https://www.nuget.org/packages/Quilt4Net.Toolkit.Live) and add one line after each feature that should be live. It uses the address and API key of that feature.

```csharp
builder.AddQuilt4NetRemoteConfiguration();
builder.AddQuilt4NetLiveConfiguration();

builder.AddQuilt4NetBlazorContent(); // or AddQuilt4NetContent()
builder.AddQuilt4NetLiveContent();
```

Nothing else changes: read toggles, values and content as before. The API key needs the scope `config:read` for configuration and `content:read` for content. The two share one connection when their address and API key are the same.

## Live configuration

- The host opens one SignalR connection and says which environment, version and applications it reads values for.
- Quilt4Net answers with every value resolved for them, and sends the whole set again whenever one of them changes.
- While values are pushed, reads are served from memory whatever their lifetime. The set is still loaded over HTTP now and then, as without this package.
- When the connection is lost, every value is read again each `PollInterval` until it is back. The last known values stay in use meanwhile.

The host counts as live from the first set it receives, not from the connection itself.

## Live content

- The host says which applications and languages it has loaded, and again when a new one is loaded. Only those are pushed.
- When a text changes, Quilt4Net sends the changed keys, resolved for the host's environment. That goes for a text edited on the web, a finished translation and a change made by another host.
- A deleted key goes back to the application's own default at the next read.
- A large change, such as an import or a new stage for an environment, is not sent key by key. Quilt4Net asks the hosts to load the language again instead, spread out in time.
- When the connection is lost, content is loaded over HTTP as without this package. When it is back, each language is loaded once, so nothing that changed meanwhile is missed.
- An open Blazor page shows the new text without being loaded again, when it uses the components of [Quilt4Net.Toolkit.Blazor](https://www.nuget.org/packages/Quilt4Net.Toolkit.Blazor).

Content pages (`ContentPageView` and `ContentMenu`) are not pushed. They are read when they are opened.

## Is it live?

`IConfigurationDeliveryService.Status` says how changes reach the application: `Live`, `Polling` with the reason in `Problem`, `Connecting`, `OnRead` (this package is not used) or `NoApiKey`. `RemoteConfigurationAdmin` in [Quilt4Net.Toolkit.Blazor](https://www.nuget.org/packages/Quilt4Net.Toolkit.Blazor) shows it above the list.

Subscribe to `IConfigurationDeliveryService.ValuesChanged` to render a page again when a value changes. It can be raised on any thread, so use `InvokeAsync` in a component.

`IContentDeliveryService` says the same for content: `Live`, `Periodic` with the reason in `Problem`, `Connecting` or `NoApiKey`. Its `ContentChanged` event names the application, the language and the keys that changed, for a page that reads content in code. The Connection tab of `Quilt4NetPanel` shows both.

## LiveConfigurationOptions

| Property | Default | Description |
|----------|---------|-------------|
| `PollInterval` | `1m` | How often every value is read again while the connection is down. Each wait is spread by up to a fifth either way, so hosts that lost the server together do not come back together. |
| `ConnectTimeout` | `10s` | How long the first connection may take before the host starts polling. |

Configuration path: `Quilt4Net:LiveConfiguration`

## LiveContentOptions

| Property | Default | Description |
|----------|---------|-------------|
| `RetryInterval` | `1m` | How often the host asks for changes again while the server does not push them. Each wait is spread by up to a fifth either way. |
| `ConnectTimeout` | `10s` | How long the first connection may take before the status says that content is not live. |

Configuration path: `Quilt4Net:LiveContent`

## Good to know

- **Server hosts only.** The package uses [Tharga.Communication](https://www.nuget.org/packages/Tharga.Communication), which needs the ASP.NET Core runtime. Browser (WebAssembly) and desktop applications use `Quilt4Net.Toolkit` alone and read a changed value when its lifetime runs out.
- **An application with a Tharga.Communication client of its own keeps it.** This one is registered under the name `Quilt4Net`, or `Quilt4Net.Content` for content with a connection of its own.
- **Outgoing traffic** goes to the Quilt4Net address over HTTPS (WebSocket, path `/hub/toolkit`). A proxy that refuses WebSockets makes SignalR fall back to other transports.
- **A server that does not push content** leaves it loaded over HTTP, and the status says so. Live configuration is not affected.
- **Without an API key** no connection is tried.
