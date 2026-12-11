using Gateway.Domain.ProxyConfig;
using Gateway.Infrastructure.Yarp;

namespace Gateway.Tests.Yarp;

public sealed class YarpConfigMapperTests {
    private static ProxyConfigRoot BuildConfig() {
        var root = new ProxyConfigRoot(version: 3);

        var orders = new ProxyRoute("orders_all", "orders_cluster", "/orders/{**catch-all}", "ProxyPolicy");
        orders.AddTransform(new RouteTransform("PathPattern", "/{**catch-all}"));
        orders.AddTransform(new RouteTransform("RequestHeaderOriginalHost", "true"));

        var health = new ProxyRoute("orders_health", "orders_cluster", "/orders-health");

        var disabledRoute = new ProxyRoute("legacy", "orders_cluster", "/legacy/{**catch-all}");
        disabledRoute.Disable();

        var cluster = new ProxyCluster("orders_cluster");
        cluster.AddDestination(new ProxyDestination("d1", "http://orders-1:8080/"));
        cluster.AddDestination(new ProxyDestination("d2", "http://orders-2:8080/"));
        var disabledDestination = new ProxyDestination("d3", "http://orders-3:8080/");
        disabledDestination.Disable();
        cluster.AddDestination(disabledDestination);

        var disabledCluster = new ProxyCluster("old_cluster");
        disabledCluster.AddDestination(new ProxyDestination("d1", "http://old:8080/"));
        disabledCluster.Disable();

        root.AddRoute(orders);
        root.AddRoute(health);
        root.AddRoute(disabledRoute);
        root.AddCluster(cluster);
        root.AddCluster(disabledCluster);

        return root;
    }

    [Fact]
    public void Map_ReturnsOnlyActiveRoutes() {
        var (routes, _) = YarpConfigMapper.Map(BuildConfig());

        routes.Select(r => r.RouteId).Should().BeEquivalentTo("orders_all", "orders_health");
    }

    [Fact]
    public void Map_CopiesRouteMatchClusterAndAuthorizationPolicy() {
        var (routes, _) = YarpConfigMapper.Map(BuildConfig());

        var orders = routes.Single(r => r.RouteId == "orders_all");
        orders.ClusterId.Should().Be("orders_cluster");
        orders.Match.Path.Should().Be("/orders/{**catch-all}");
        orders.AuthorizationPolicy.Should().Be("ProxyPolicy");

        routes.Single(r => r.RouteId == "orders_health").AuthorizationPolicy.Should().BeNull();
    }

    [Fact]
    public void Map_MapsEachTransformToAKeyValueDictionary() {
        var (routes, _) = YarpConfigMapper.Map(BuildConfig());

        var transforms = routes.Single(r => r.RouteId == "orders_all").Transforms;

        transforms.Should().NotBeNull().And.HaveCount(2);
        transforms![0].Should().Contain("PathPattern", "/{**catch-all}");
        transforms[1].Should().Contain("RequestHeaderOriginalHost", "true");
    }

    [Fact]
    public void Map_LeavesTransformsNull_WhenRouteHasNone() {
        var (routes, _) = YarpConfigMapper.Map(BuildConfig());

        routes.Single(r => r.RouteId == "orders_health").Transforms.Should().BeNull();
    }

    [Fact]
    public void Map_ReturnsOnlyActiveClustersWithActiveDestinations() {
        var (_, clusters) = YarpConfigMapper.Map(BuildConfig());

        var cluster = clusters.Should().ContainSingle().Subject;
        cluster.ClusterId.Should().Be("orders_cluster");
        cluster.Destinations.Should().NotBeNull();
        cluster.Destinations!.Keys.Should().BeEquivalentTo("d1", "d2");
        cluster.Destinations["d1"].Address.Should().Be("http://orders-1:8080/");
    }

    [Fact]
    public void Map_DestinationLookupIsCaseInsensitive() {
        var (_, clusters) = YarpConfigMapper.Map(BuildConfig());

        clusters.Single().Destinations!.ContainsKey("D2").Should().BeTrue();
    }

    [Fact]
    public void Map_EmptyConfig_ReturnsNoRoutesOrClusters() {
        var (routes, clusters) = YarpConfigMapper.Map(new ProxyConfigRoot(1));

        routes.Should().BeEmpty();
        clusters.Should().BeEmpty();
    }
}
