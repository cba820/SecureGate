using Gateway.Application.Admin.Specifications;
using Gateway.Domain.ProxyConfig;

namespace Gateway.Tests.Specifications;

public sealed class ProxyConfigSpecificationTests {
    private static ProxyConfigRoot Inactive(long version) {
        var cfg = new ProxyConfigRoot(version, isActive: true);
        cfg.Deactivate();
        return cfg;
    }

    [Fact]
    public void ActiveProxyConfigSpec_ReturnsOnlyActiveConfigs_OrderedByVersionDescending() {
        var v1 = new ProxyConfigRoot(1);
        var v3 = new ProxyConfigRoot(3);
        var v5Inactive = Inactive(5);
        var v2 = new ProxyConfigRoot(2);

        var result = new ActiveProxyConfigSpec()
            .Evaluate(new[] { v1, v3, v5Inactive, v2 })
            .ToList();

        result.Should().Equal(v3, v2, v1);
    }

    [Fact]
    public void ActiveProxyConfigSpec_FirstResult_IsHighestActiveVersion() {
        var configs = new[] { new ProxyConfigRoot(1), Inactive(9), new ProxyConfigRoot(4) };

        var first = new ActiveProxyConfigSpec().Evaluate(configs).FirstOrDefault();

        first.Should().NotBeNull();
        first!.Version.Should().Be(4);
    }

    [Fact]
    public void ActiveProxyConfigSpec_ReturnsEmpty_WhenNoActiveConfig() {
        var result = new ActiveProxyConfigSpec().Evaluate(new[] { Inactive(1), Inactive(2) });

        result.Should().BeEmpty();
    }

    [Fact]
    public void ActiveProxyConfigSpec_IncludesRoutesTransformsClustersAndDestinations() {
        var spec = new ActiveProxyConfigSpec();

        spec.IncludeExpressions.Should().HaveCount(4);
    }

    [Fact]
    public void ProxyConfigByIdSpec_ReturnsMatchingConfig_RegardlessOfActiveFlag() {
        var target = Inactive(7);
        var configs = new[] { new ProxyConfigRoot(1), target, new ProxyConfigRoot(2) };

        var result = new ProxyConfigByIdSpec(target.Id).Evaluate(configs).ToList();

        result.Should().ContainSingle().Which.Should().BeSameAs(target);
    }

    [Fact]
    public void ProxyConfigByIdSpec_ReturnsEmpty_WhenIdDoesNotExist() {
        var configs = new[] { new ProxyConfigRoot(1), new ProxyConfigRoot(2) };

        var result = new ProxyConfigByIdSpec(Guid.NewGuid()).Evaluate(configs);

        result.Should().BeEmpty();
    }

    [Fact]
    public void ProxyConfigByIdSpec_IncludesRoutesTransformsClustersAndDestinations() {
        var spec = new ProxyConfigByIdSpec(Guid.NewGuid());

        spec.IncludeExpressions.Should().HaveCount(4);
    }
}
