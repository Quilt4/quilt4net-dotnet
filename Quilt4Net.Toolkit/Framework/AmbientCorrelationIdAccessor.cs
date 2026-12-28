namespace Quilt4Net.Toolkit.Framework;

/// <summary>
/// <see cref="ICorrelationIdAccessor"/> for a host without ASP.NET: the id of the work begun with
/// <see cref="CorrelationContext.BeginCorrelation"/>. An ASP.NET host replaces it with one that also reads the
/// <c>HttpContext</c> (<c>Quilt4Net.Toolkit.Api</c>'s <c>HttpContextCorrelationIdAccessor</c>).
/// </summary>
internal sealed class AmbientCorrelationIdAccessor : ICorrelationIdAccessor
{
    public string Current => CorrelationContext.Current;
}
