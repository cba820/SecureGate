using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Gateway.Api.Auth.Dtos;

namespace Gateway.Tests.Integration;

public sealed class GatewayApiTests : IClassFixture<GatewayApiFactory> {
    private readonly GatewayApiFactory _factory;

    public GatewayApiTests(GatewayApiFactory factory) => _factory = factory;

    private async Task<string> GetTokenAsync(HttpClient client) {
        var response = await client.PostAsJsonAsync("/auth/token",
            new TokenRequest(GatewayApiFactory.AdminUserName, GatewayApiFactory.AdminPassword));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var token = await response.Content.ReadFromJsonAsync<TokenResponse>();
        return token!.AccessToken;
    }

    [Fact]
    public async Task Health_IsAnonymous_AndReturnsOk() {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("ok");
    }

    [Fact]
    public async Task AuthToken_WithUnknownUser_Returns401() {
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/auth/token", new TokenRequest("nobody", "WrongPass_1"));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AuthToken_WithWrongPassword_Returns401() {
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/auth/token",
            new TokenRequest(GatewayApiFactory.AdminUserName, "definitely-wrong-1"));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AuthToken_WithSeededAdmin_ReturnsBearerToken() {
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/auth/token",
            new TokenRequest(GatewayApiFactory.AdminUserName, GatewayApiFactory.AdminPassword));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var token = await response.Content.ReadFromJsonAsync<TokenResponse>();
        token!.TokenType.Should().Be("Bearer");
        token.AccessToken.Should().NotBeNullOrWhiteSpace();
        token.ExpiresInSeconds.Should().BePositive();
    }

    [Fact]
    public async Task AuthMe_WithToken_ReturnsSubjectAndRoles() {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await GetTokenAsync(client));

        var response = await client.GetAsync("/auth/me");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("roles").EnumerateArray().Select(r => r.GetString())
            .Should().Contain(new[] { "admin", "gateway_user" });
    }

    [Theory]
    [InlineData("/auth/me")]
    [InlineData("/_admin/users")]
    [InlineData("/_admin/roles")]
    [InlineData("/admin/proxy-config/active")]
    [InlineData("/admin/proxy-config/routes")]
    public async Task ProtectedEndpoints_WithoutToken_Return401(string path) {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AdminEndpoint_WithInvalidToken_Returns401() {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-jwt");

        var response = await client.GetAsync("/_admin/users");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AdminLogin_ThenListRoles_ReturnsSeededRoles() {
        using var client = _factory.CreateClient();

        var login = await client.PostAsJsonAsync("/_admin/auth/login",
            new { email = GatewayApiFactory.AdminEmail, password = GatewayApiFactory.AdminPassword });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        using var loginJson = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        var token = loginJson.RootElement.GetProperty("accessToken").GetString();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var roles = await client.GetAsync("/_admin/roles");

        roles.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await roles.Content.ReadAsStringAsync();
        body.Should().Contain("admin").And.Contain("gateway_user");
    }

    [Fact]
    public async Task ActiveProxyConfig_WithAdminToken_ReturnsSeededConfig() {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await GetTokenAsync(client));

        var response = await client.GetAsync("/admin/proxy-config/active");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("isActive").GetBoolean().Should().BeTrue();
        json.RootElement.GetProperty("routes").GetArrayLength().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task ProxiedRoute_WithoutToken_Returns401() {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/apicertificado/anything");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
