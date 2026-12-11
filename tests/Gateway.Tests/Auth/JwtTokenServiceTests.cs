using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Gateway.Api.Auth.Dtos;
using Gateway.Api.Auth.Services;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Gateway.Tests.Auth;

public sealed class JwtTokenServiceTests {
    private static readonly JwtOptions Options = new() {
        Issuer = "Gateway.Api.Tests",
        Audience = "Tests.Audience",
        SigningKey = "unit-test-signing-key-with-at-least-32-characters",
        AccessTokenMinutes = 15
    };

    private static JwtTokenService CreateSut(JwtOptions? options = null)
        => new(Microsoft.Extensions.Options.Options.Create(options ?? Options));

    private static TokenValidationParameters ValidationParameters(string signingKey) => new() {
        ValidateIssuer = true,
        ValidIssuer = Options.Issuer,
        ValidateAudience = true,
        ValidAudience = Options.Audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
        ValidateLifetime = true,
        ClockSkew = TimeSpan.Zero
    };

    [Fact]
    public void CreateAccessToken_ReturnsBearerTokenWithConfiguredLifetime() {
        var sut = CreateSut();

        var response = sut.CreateAccessToken("alice", new[] { "gateway_user" });

        response.TokenType.Should().Be("Bearer");
        response.ExpiresInSeconds.Should().Be(15 * 60);
        response.AccessToken.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void CreateAccessToken_SetsIssuerAudienceAndExpiry() {
        var sut = CreateSut();
        var before = DateTime.UtcNow.AddSeconds(-1);

        var token = new JwtSecurityTokenHandler().ReadJwtToken(
            sut.CreateAccessToken("alice", Array.Empty<string>()).AccessToken);

        token.Issuer.Should().Be(Options.Issuer);
        token.Audiences.Should().Contain(Options.Audience);
        token.SignatureAlgorithm.Should().Be(SecurityAlgorithms.HmacSha256);
        token.ValidTo.Should().BeCloseTo(before.AddMinutes(Options.AccessTokenMinutes), TimeSpan.FromSeconds(5));
        token.ValidFrom.Should().BeCloseTo(before, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void CreateAccessToken_IncludesSubjectJtiIatAndRoles() {
        var sut = CreateSut();

        var token = new JwtSecurityTokenHandler().ReadJwtToken(
            sut.CreateAccessToken("alice", new[] { "admin", "gateway_user" }).AccessToken);

        token.Subject.Should().Be("alice");
        token.Id.Should().NotBeNullOrWhiteSpace();
        token.Claims.Should().Contain(c => c.Type == JwtRegisteredClaimNames.Iat);
        token.Claims
            .Where(c => c.Type == ClaimTypes.Role)
            .Select(c => c.Value)
            .Should().BeEquivalentTo("admin", "gateway_user");
    }

    [Fact]
    public void CreateAccessToken_GeneratesUniqueJtiPerToken() {
        var sut = CreateSut();
        var handler = new JwtSecurityTokenHandler();

        var first = handler.ReadJwtToken(sut.CreateAccessToken("alice", Array.Empty<string>()).AccessToken);
        var second = handler.ReadJwtToken(sut.CreateAccessToken("alice", Array.Empty<string>()).AccessToken);

        first.Id.Should().NotBe(second.Id);
    }

    [Fact]
    public void CreateAccessToken_SignatureValidatesWithConfiguredKey() {
        var sut = CreateSut();
        var jwt = sut.CreateAccessToken("alice", new[] { "admin" }).AccessToken;

        var principal = new JwtSecurityTokenHandler()
            .ValidateToken(jwt, ValidationParameters(Options.SigningKey), out var validated);

        validated.Should().BeOfType<JwtSecurityToken>();
        principal.IsInRole("admin").Should().BeTrue();
    }

    [Fact]
    public void CreateAccessToken_SignatureFailsWithDifferentKey() {
        var sut = CreateSut();
        var jwt = sut.CreateAccessToken("alice", Array.Empty<string>()).AccessToken;

        var act = () => new JwtSecurityTokenHandler()
            .ValidateToken(jwt, ValidationParameters("another-signing-key-with-at-least-32-chars!!"), out _);

        act.Should().Throw<SecurityTokenInvalidSignatureException>();
    }
}
