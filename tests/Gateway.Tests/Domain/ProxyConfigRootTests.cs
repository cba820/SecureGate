using Gateway.Domain.ProxyConfig;

namespace Gateway.Tests.Domain;

public sealed class ProxyConfigRootTests {
    [Fact]
    public void PublishNewVersion_IncrementsVersion_AndKeepsConfigActive() {
        var root = new ProxyConfigRoot(version: 3);

        root.PublishNewVersion();

        root.Version.Should().Be(4);
        root.IsActive.Should().BeTrue();
    }

    [Fact]
    public void ActivateAsVersion_ActivatesInactiveConfig_WithGivenVersion() {
        var root = new ProxyConfigRoot(version: 1, isActive: false);

        root.ActivateAsVersion(7);

        root.IsActive.Should().BeTrue();
        root.Version.Should().Be(7);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ActivateAsVersion_WithNonPositiveVersion_Throws(long version) {
        var root = new ProxyConfigRoot(version: 1, isActive: false);

        var act = () => root.ActivateAsVersion(version);

        act.Should().Throw<ArgumentOutOfRangeException>();
        root.IsActive.Should().BeFalse();
    }

    [Fact]
    public void Deactivate_MarksConfigInactive_WithoutChangingVersion() {
        var root = new ProxyConfigRoot(version: 2);

        root.Deactivate();

        root.IsActive.Should().BeFalse();
        root.Version.Should().Be(2);
    }
}
