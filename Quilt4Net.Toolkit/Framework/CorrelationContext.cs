using Microsoft.Extensions.Logging;

namespace Quilt4Net.Toolkit.Framework;

/// <summary>
/// The correlation id of the work going on: a request, or a piece of work that is not one, such as a run of a
/// background job. It follows the work across <c>await</c> and into the tasks it starts.
/// </summary>
/// <remarks>
/// A request has its id from <c>UseQuilt4NetLogging()</c> (Quilt4Net.Toolkit.Api). Other work begins its own with
/// <see cref="BeginCorrelation"/>.
/// </remarks>
public static class CorrelationContext
{
    private static readonly AsyncLocal<string> Ambient = new();

    /// <summary>The id of the work going on, or <c>null</c> when it has none.</summary>
    public static string Current => Ambient.Value;

    /// <summary>
    /// Gives the work until the returned value is disposed one id: on its log rows (with
    /// <see cref="Quilt4NetLoggingOptions.IncludeScopes"/>), on its queries and outgoing calls, and passed on by the
    /// clients that forward it.
    /// <code>using var _ = _logger.BeginCorrelation();</code>
    /// </summary>
    /// <param name="logger">Any logger of the application. The id reaches the rows of all of them.</param>
    /// <param name="correlationId">The id to use, such as one that came with a message. A new one when empty.</param>
    public static IDisposable BeginCorrelation(this ILogger logger, string correlationId = null)
    {
        ArgumentNullException.ThrowIfNull(logger);

        var id = string.IsNullOrWhiteSpace(correlationId) ? Guid.NewGuid().ToString() : correlationId;
        var work = new Work(Ambient.Value, logger.BeginScope(new Dictionary<string, object> { [CorrelationConstants.ItemKey] = id }));
        Ambient.Value = id;
        return work;
    }

    private sealed class Work(string outer, IDisposable scope) : IDisposable
    {
        private bool _ended;

        public void Dispose()
        {
            if (_ended) return;
            _ended = true;

            Ambient.Value = outer;
            scope?.Dispose();
        }
    }
}
