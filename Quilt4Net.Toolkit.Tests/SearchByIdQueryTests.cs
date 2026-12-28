using AwesomeAssertions;
using Quilt4Net.Toolkit.Features.ApplicationInsights;
using Xunit;

namespace Quilt4Net.Toolkit.Tests;

public class SearchByIdQueryTests
{
    [Fact]
    public void A_correlation_id_also_finds_the_steps()
    {
        var query = ApplicationInsightsService.BuildSearchByIdQuery("OperationId == 'x'", includeSteps: true);

        query.Should().Contain("union withsource=_Source AppTraces, AppExceptions, AppRequests, AppDependencies").And.Contain("| where OperationId == 'x'");
    }

    [Fact]
    public void An_incident_id_is_only_looked_for_where_it_can_be()
    {
        ApplicationInsightsService.BuildSearchByIdQuery("true").Should().Contain("AppTraces, AppExceptions, AppRequests").And.NotContain("AppDependencies\n|");
    }
}
