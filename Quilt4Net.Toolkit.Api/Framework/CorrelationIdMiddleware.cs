using System.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Quilt4Net.Toolkit.Framework;

namespace Quilt4Net.Toolkit.Api.Framework;

public class CorrelationIdMiddleware
{
    private const string HeaderName = CorrelationConstants.HeaderName;

    // The id is written on every row of the request, so a caller may not make it as long as a header can be.
    private const int MaxLength = 128;

    private readonly RequestDelegate _next;
    private readonly ILogger<CorrelationIdMiddleware> _logger;

    public CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Headers.TryGetValue(HeaderName, out var headerValue) || string.IsNullOrWhiteSpace(headerValue) || headerValue.ToString().Length > MaxLength)
        {
            headerValue = Guid.NewGuid().ToString();
        }

        var correlationId = headerValue.ToString();
        context.Response.Headers[HeaderName] = correlationId;
        context.Items[CorrelationConstants.ItemKey] = correlationId;

        // The span of the request started before there was an id, so it is put there now. This makes the id land on
        // AppRequests also for a path whose requests are not logged.
        (context.Features.Get<IHttpActivityFeature>()?.Activity ?? Activity.Current)?.SetTag(CorrelationConstants.ItemKey, correlationId);

        // Everything done for the request has the id: its log rows (scope values only reach customDimensions when
        // scope capture is on, AddQuilt4NetLogging(o => o.IncludeScopes = true)), its queries and outgoing calls,
        // and the calls of clients that pass it on.
        using (_logger.BeginCorrelation(correlationId))
        {
            await _next(context);
        }
    }
}
