using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Gateway.Tests.Integration;

/// <summary>
/// Switching the active proxy config must activate the target and give it a version higher
/// than any other, so the polling provider notices the switch. Runs on its own database
/// because it replaces the active config.
/// </summary>
public sealed class ProxyConfigSwitchTests : IClassFixture<GatewayApiFactory> {
    private readonly GatewayApiFactory _factory;

    public ProxyConfigSwitchTests(GatewayApiFactory factory) => _factory = factory;

    private static async Task<(Guid Id, long Version)> GetActiveAsync(HttpClient admin) {
        var response = await admin.GetAsync("/admin/proxy-config/active");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (json.RootElement.GetProperty("id").GetGuid(), json.RootElement.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task SetActive_ActivatesInactiveTarget_AndYarpFollows() {
        using var admin = await ProxyTestHelpers.CreateAdminClientAsync(_factory);
        using var anonymous = _factory.CreateClient();

        var seeded = await GetActiveAsync(admin);
        await ProxyTestHelpers.WaitForStatusAsync(anonymous, "/sample-api/ping", HttpStatusCode.Unauthorized);

        // A new, empty and inactive config.
        var create = await admin.PostAsJsonAsync("/admin/proxy-config", new { version = 1, isActive = false });
        create.StatusCode.Should().Be(HttpStatusCode.Created);
        using var created = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var emptyId = created.RootElement.GetProperty("id").GetGuid();

        (await admin.PostAsync($"/admin/proxy-config/{emptyId}/set-active", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var afterSwitch = await GetActiveAsync(admin);
        afterSwitch.Id.Should().Be(emptyId);
        afterSwitch.Version.Should().BeGreaterThan(seeded.Version);

        // The empty config has no routes, so YARP stops serving the seeded one.
        await ProxyTestHelpers.WaitForStatusAsync(anonymous, "/sample-api/ping", HttpStatusCode.NotFound);

        // Switching back re-activates the seeded config with an even higher version.
        (await admin.PostAsync($"/admin/proxy-config/{seeded.Id}/set-active", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var afterSwitchBack = await GetActiveAsync(admin);
        afterSwitchBack.Id.Should().Be(seeded.Id);
        afterSwitchBack.Version.Should().BeGreaterThan(afterSwitch.Version);

        await ProxyTestHelpers.WaitForStatusAsync(anonymous, "/sample-api/ping", HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SetActive_OnUnknownId_Returns404() {
        using var admin = await ProxyTestHelpers.CreateAdminClientAsync(_factory);

        var response = await admin.PostAsync($"/admin/proxy-config/{Guid.NewGuid()}/set-active", null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
