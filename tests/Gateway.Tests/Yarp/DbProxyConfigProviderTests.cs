using Gateway.Domain.Abstractions;
using Gateway.Domain.ProxyConfig;
using Gateway.Infrastructure.Yarp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Yarp.ReverseProxy.Configuration;

namespace Gateway.Tests.Yarp;

public sealed class DbProxyConfigProviderTests {
    /// <summary>In-memory IProxyConfigStore whose active config can be swapped by the test.</summary>
    private sealed class FakeProxyConfigStore : IProxyConfigStore {
        public ProxyConfigRoot? Active { get; set; }
        public int FullLoads { get; private set; }

        public Task<ProxyConfigRoot?> GetActiveAsync(CancellationToken ct) {
            FullLoads++;
            return Task.FromResult(Active);
        }

        public Task<long?> GetActiveVersionAsync(CancellationToken ct)
            => Task.FromResult(Active?.Version);
    }

    private static ProxyConfigRoot Config(long version, params string[] routeIds) {
        var root = new ProxyConfigRoot(version);
        var cluster = new ProxyCluster("cluster");
        cluster.AddDestination(new ProxyDestination("d1", "http://downstream:8080/"));
        root.AddCluster(cluster);
        foreach (var id in routeIds)
            root.AddRoute(new ProxyRoute(id, "cluster", $"/{id}/{{**catch-all}}"));
        return root;
    }

    private static DbProxyConfigProvider CreateProvider(IProxyConfigStore store, TimeSpan pollInterval) {
        var services = new ServiceCollection();
        services.AddSingleton<IProxyConfigStore>(store);
        var sp = services.BuildServiceProvider();

        return new DbProxyConfigProvider(
            sp.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new DbProxyConfigProviderOptions { PollInterval = pollInterval }),
            NullLogger<DbProxyConfigProvider>.Instance);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null) {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (!condition()) {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition was not met in time.");
            await Task.Delay(20);
        }
    }

    [Fact]
    public void GetConfig_BeforeStart_ReturnsEmptyConfig() {
        var provider = CreateProvider(new FakeProxyConfigStore(), TimeSpan.FromMinutes(1));

        var config = provider.GetConfig();

        config.Routes.Should().BeEmpty();
        config.Clusters.Should().BeEmpty();
    }

    [Fact]
    public async Task Start_LoadsActiveConfigFromStore_AndSignalsChange() {
        var store = new FakeProxyConfigStore { Active = Config(1, "orders") };
        var provider = CreateProvider(store, TimeSpan.FromMinutes(1));
        var initial = provider.GetConfig();

        await provider.StartAsync(CancellationToken.None);
        try {
            await WaitUntilAsync(() => provider.GetConfig().Routes.Count == 1);

            var loaded = provider.GetConfig();
            loaded.Routes.Single().RouteId.Should().Be("orders");
            loaded.Clusters.Single().ClusterId.Should().Be("cluster");
            initial.ChangeToken.HasChanged.Should().BeTrue("YARP must be notified that a new config is available");
        }
        finally {
            await provider.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Polling_ReloadsWhenActiveVersionChanges() {
        var store = new FakeProxyConfigStore { Active = Config(1, "orders") };
        var provider = CreateProvider(store, TimeSpan.FromMilliseconds(50));

        await provider.StartAsync(CancellationToken.None);
        try {
            await WaitUntilAsync(() => provider.GetConfig().Routes.Count == 1);
            var v1 = provider.GetConfig();

            store.Active = Config(2, "orders", "invoices");

            await WaitUntilAsync(() => provider.GetConfig().Routes.Count == 2);
            provider.GetConfig().Routes.Select(r => r.RouteId).Should().BeEquivalentTo("orders", "invoices");
            v1.ChangeToken.HasChanged.Should().BeTrue();
        }
        finally {
            await provider.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Polling_DoesNotReload_WhenVersionIsUnchanged() {
        var store = new FakeProxyConfigStore { Active = Config(1, "orders") };
        var provider = CreateProvider(store, TimeSpan.FromMilliseconds(30));

        await provider.StartAsync(CancellationToken.None);
        try {
            await WaitUntilAsync(() => provider.GetConfig().Routes.Count == 1);
            var loaded = provider.GetConfig();

            // Same version, different content: the provider only compares versions.
            store.Active = Config(1, "orders", "invoices");
            await Task.Delay(300);

            provider.GetConfig().Should().BeSameAs(loaded);
            store.FullLoads.Should().Be(1);
        }
        finally {
            await provider.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Start_KeepsEmptyConfig_WhenStoreHasNoActiveConfig() {
        var provider = CreateProvider(new FakeProxyConfigStore(), TimeSpan.FromMinutes(1));

        await provider.StartAsync(CancellationToken.None);
        await provider.StopAsync(CancellationToken.None);

        provider.GetConfig().Routes.Should().BeEmpty();
        provider.GetConfig().Clusters.Should().BeEmpty();
    }

    [Fact]
    public async Task StartAsync_LoadsConfigBeforeReturning_SoRoutesExistOnFirstRequest() {
        var store = new FakeProxyConfigStore { Active = Config(1, "orders") };
        var provider = CreateProvider(store, TimeSpan.FromMinutes(1));

        await provider.StartAsync(CancellationToken.None);
        try {
            // No waiting: the host starts serving requests right after the hosted services start.
            provider.GetConfig().Routes.Should().ContainSingle(r => r.RouteId == "orders");
            store.FullLoads.Should().Be(1);
        }
        finally {
            await provider.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task StartAsync_WhenStoreFails_DoesNotThrow_AndPollingRecovers() {
        var store = new FlakyProxyConfigStore(failuresBeforeSuccess: 1, Config(1, "orders"));
        var provider = CreateProvider(store, TimeSpan.FromMilliseconds(30));

        await provider.StartAsync(CancellationToken.None);
        try {
            provider.GetConfig().Routes.Should().BeEmpty();

            await WaitUntilAsync(() => provider.GetConfig().Routes.Count == 1);
            provider.GetConfig().Routes.Single().RouteId.Should().Be("orders");
        }
        finally {
            await provider.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Store that throws on the first full loads, like a database that is not up yet.</summary>
    private sealed class FlakyProxyConfigStore : IProxyConfigStore {
        private readonly ProxyConfigRoot _active;
        private int _remainingFailures;

        public FlakyProxyConfigStore(int failuresBeforeSuccess, ProxyConfigRoot active) {
            _remainingFailures = failuresBeforeSuccess;
            _active = active;
        }

        public Task<ProxyConfigRoot?> GetActiveAsync(CancellationToken ct) {
            if (_remainingFailures-- > 0)
                throw new InvalidOperationException("Database not available yet.");
            return Task.FromResult<ProxyConfigRoot?>(_active);
        }

        public Task<long?> GetActiveVersionAsync(CancellationToken ct)
            => Task.FromResult<long?>(_active.Version);
    }

    [Fact]
    public void Provider_ImplementsYarpProxyConfigProvider() {
        var provider = CreateProvider(new FakeProxyConfigStore(), TimeSpan.FromMinutes(1));

        provider.Should().BeAssignableTo<IProxyConfigProvider>();
    }
}
