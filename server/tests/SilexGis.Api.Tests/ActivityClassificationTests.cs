// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.ActivityLog;
using SilexGis.Api.Tests.Support;

namespace SilexGis.Api.Tests;

/// <summary>
/// Holds the activity log's list of routes to the routes there are: every name the list gives is
/// a route's, so a renamed handler cannot leave its route classed by default without anyone
/// noticing; and every route whose acts are kept has a name of its own to be kept under.
/// </summary>
public sealed class ActivityClassificationTests : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;

    public ActivityClassificationTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

    [Fact]
    public void Every_route_the_list_names_is_a_route_of_the_api()
    {
        var names = Operations().Select(o => o.Name).ToHashSet(StringComparer.Ordinal);
        // Read from the running application: a list read from nowhere would hold every name to nothing.
        names.Count.ShouldBeGreaterThan(500);
        ActivityRoutes.NamedOperations.Where(n => !names.Contains(n)).Order().ShouldBeEmpty();
    }

    [Fact]
    public void Every_route_whose_acts_are_kept_has_a_name_to_keep_them_under()
    {
        Operations()
            .Where(o => ActivityRoutes.ClassOf(o.Name, o.Method) is not (ActivityRouteClass.Read or ActivityRouteClass.Noise))
            .Where(o => o.Name.StartsWith('/'))
            .Select(o => $"{o.Method} {o.Name}")
            .ShouldBeEmpty();
    }

    public void Dispose() => factory.Dispose();

    private List<(string Method, string Name)> Operations() =>
        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
                .Zip(ActivityCaptureMiddleware.OperationNamesOf(e), (m, n) => (m, n)))
            .ToList();
}
