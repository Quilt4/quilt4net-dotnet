using System.Diagnostics;
using OpenTelemetry;
using Quilt4Net.Toolkit.Framework;

namespace Quilt4Net.Toolkit.Features.Logging;

/// <summary>
/// Puts the correlation id of the work going on (<see cref="CorrelationContext"/>) on every step of it: queries and
/// outgoing calls, which are rows in <c>AppDependencies</c>.
/// </summary>
/// <remarks>
/// At the start of the step, since what started it may have ended before the step does. The span of a request starts
/// before there is an id; the middleware puts it there.
/// </remarks>
internal sealed class CorrelationIdActivityProcessor : BaseProcessor<Activity>
{
    public override void OnStart(Activity data)
    {
        var id = CorrelationContext.Current;
        if (id != null && data.GetTagItem(CorrelationConstants.ItemKey) == null) data.SetTag(CorrelationConstants.ItemKey, id);
    }
}
