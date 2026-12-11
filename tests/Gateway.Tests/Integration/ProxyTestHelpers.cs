using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Gateway.Api.Auth.Dtos;

namespace Gateway.Tests.Integration;

internal static class ProxyTestHelpers {
    public static async Task<HttpClient> CreateAdminClientAsync(GatewayApiFactory factory) {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/token",
            new TokenRequest(GatewayApiFactory.AdminUserName, GatewayApiFactory.AdminPassword));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var token = await response.Content.ReadFromJsonAsync<TokenResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        return client;
    }

    /// <summary>
    /// Polls an anonymous request until it returns the expected status. Proxy routes are
    /// protected by ProxyPolicy, so an existing route answers 401 and a missing one 404:
    /// that difference tells whether YARP has loaded a route.
    /// </summary>
    public static async Task WaitForStatusAsync(
        HttpClient anonymous, string path, HttpStatusCode expected, TimeSpan? timeout = null) {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        HttpStatusCode last;
        do {
            using var response = await anonymous.GetAsync(path);
            last = response.StatusCode;
            if (last == expected)
                return;
            await Task.Delay(100);
        } while (DateTime.UtcNow < deadline);

        last.Should().Be(expected, $"GET {path} should return {(int)expected} once the proxy config is reloaded");
    }
}
