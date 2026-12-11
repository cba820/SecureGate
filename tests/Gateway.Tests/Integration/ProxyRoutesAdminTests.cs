using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Gateway.Tests.Integration;

/// <summary>
/// Regression tests for the database-backed proxy configuration: routes stored in the
/// database must work next to the static routes of reverseproxy.json, and changes made
/// through the admin API must reach YARP without restarting the gateway.
/// </summary>
public sealed class ProxyRoutesAdminTests : IClassFixture<GatewayApiFactory> {
    private readonly GatewayApiFactory _factory;

    public ProxyRoutesAdminTests(GatewayApiFactory factory) => _factory = factory;

    private static async Task<long> ReadVersionAsync(HttpResponseMessage response) {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("version").GetInt64();
    }

    [Fact]
    public async Task DatabaseRoute_IsServed_AlongsideFileRoute() {
        using var anonymous = _factory.CreateClient();

        // Seeded in the database: existed before, but was rejected by YARP as a duplicate of the file route.
        await ProxyTestHelpers.WaitForStatusAsync(anonymous, "/sample-api/ping", HttpStatusCode.Unauthorized);
        // Defined only in the file-based configuration.
        await ProxyTestHelpers.WaitForStatusAsync(anonymous, "/static/ping", HttpStatusCode.Unauthorized);
        // No route at all.
        await ProxyTestHelpers.WaitForStatusAsync(anonymous, "/not-a-route/ping", HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AdminChanges_AreAppliedLive_WithoutRestart() {
        using var admin = await ProxyTestHelpers.CreateAdminClientAsync(_factory);
        using var anonymous = _factory.CreateClient();

        await ProxyTestHelpers.WaitForStatusAsync(anonymous, "/live/ping", HttpStatusCode.NotFound);

        var cluster = await admin.PostAsJsonAsync("/admin/proxy-config/clusters", new { clusterId = "live_cluster" });
        cluster.StatusCode.Should().Be(HttpStatusCode.OK);
        var versionAfterCluster = await ReadVersionAsync(cluster);

        var destination = await admin.PostAsJsonAsync("/admin/proxy-config/clusters/live_cluster/destinations",
            new { destinationId = "d1", address = "http://localhost:5198/" });
        destination.StatusCode.Should().Be(HttpStatusCode.OK);
        var versionAfterDestination = await ReadVersionAsync(destination);

        var route = await admin.PostAsJsonAsync("/admin/proxy-config/routes", new {
            routeId = "live_route",
            clusterId = "live_cluster",
            pathMatch = "/live/{**catch-all}",
            authorizationPolicy = "ProxyPolicy",
            transforms = new[] { new { key = "PathPattern", value = "/{**catch-all}" } }
        });
        route.StatusCode.Should().Be(HttpStatusCode.OK);
        var versionAfterRoute = await ReadVersionAsync(route);

        versionAfterDestination.Should().BeGreaterThan(versionAfterCluster);
        versionAfterRoute.Should().BeGreaterThan(versionAfterDestination);

        // The new route is picked up by the polling provider: 404 → 401 (exists, requires a token).
        await ProxyTestHelpers.WaitForStatusAsync(anonymous, "/live/ping", HttpStatusCode.Unauthorized);

        var disable = await admin.DeleteAsync("/admin/proxy-config/routes/live_route");
        disable.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadVersionAsync(disable)).Should().BeGreaterThan(versionAfterRoute);

        await ProxyTestHelpers.WaitForStatusAsync(anonymous, "/live/ping", HttpStatusCode.NotFound);

        // The seeded route keeps working after the reloads.
        await ProxyTestHelpers.WaitForStatusAsync(anonymous, "/sample-api/ping", HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AddRoute_WithIdDefinedInReverseProxyJson_Returns409() {
        using var admin = await ProxyTestHelpers.CreateAdminClientAsync(_factory);

        var response = await admin.PostAsJsonAsync("/admin/proxy-config/routes", new {
            routeId = GatewayApiFactory.StaticRouteId.ToUpperInvariant(),
            clusterId = "sample_api_cluster",
            pathMatch = "/other/{**catch-all}"
        });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AddCluster_WithIdDefinedInReverseProxyJson_Returns409() {
        using var admin = await ProxyTestHelpers.CreateAdminClientAsync(_factory);

        var response = await admin.PostAsJsonAsync("/admin/proxy-config/clusters",
            new { clusterId = GatewayApiFactory.StaticClusterId });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AddRoute_WithDuplicateActiveId_Returns409() {
        using var admin = await ProxyTestHelpers.CreateAdminClientAsync(_factory);

        var response = await admin.PostAsJsonAsync("/admin/proxy-config/routes", new {
            routeId = "SAMPLE_API_ALL",
            clusterId = "sample_api_cluster",
            pathMatch = "/duplicate/{**catch-all}"
        });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task DisableCluster_StillUsedByActiveRoute_Returns409() {
        using var admin = await ProxyTestHelpers.CreateAdminClientAsync(_factory);

        var response = await admin.DeleteAsync("/admin/proxy-config/clusters/sample_api_cluster");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain("sample_api_all");
    }
}
