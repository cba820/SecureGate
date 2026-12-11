using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace Gateway.Tests.Integration;

/// <summary>
/// Boots the real Gateway.Api pipeline against a throw-away SQLite file database.
/// The Development environment makes the API apply EF Core migrations and seed
/// roles, the bootstrap admin user and the default proxy config on startup.
/// </summary>
public sealed class GatewayApiFactory : WebApplicationFactory<Program> {
    public const string AdminUserName = "admin";
    public const string AdminEmail = "admin@tests.local";
    public const string AdminPassword = "Integration_Test_1";
    public const string StaticRouteId = "static_route";
    public const string StaticClusterId = "static_cluster";

    private readonly string _databaseDirectory =
        Path.Combine(Path.GetTempPath(), "securegate-tests", Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder) {
        builder.UseEnvironment("Development");

        var dbPath = Path.Combine(_databaseDirectory, "gateway.db");
        builder.UseSetting("Database:Provider", "Sqlite");
        builder.UseSetting("Database:Sqlite:ConnectionString", $"Data Source={dbPath}");

        builder.UseSetting("Seed:Admin:UserName", AdminUserName);
        builder.UseSetting("Seed:Admin:Email", AdminEmail);
        builder.UseSetting("Seed:Admin:Password", AdminPassword);

        // A static route in the file-based YARP config, so the tests exercise it side by side
        // with the database-backed routes (both providers are validated together by YARP).
        builder.UseSetting($"ReverseProxy:Routes:{StaticRouteId}:ClusterId", StaticClusterId);
        builder.UseSetting($"ReverseProxy:Routes:{StaticRouteId}:AuthorizationPolicy", "ProxyPolicy");
        builder.UseSetting($"ReverseProxy:Routes:{StaticRouteId}:Match:Path", "/static/{**catch-all}");
        builder.UseSetting($"ReverseProxy:Clusters:{StaticClusterId}:Destinations:d1:Address", "http://localhost:5199/");

        // Poll the database often so admin changes reach YARP quickly in tests.
        builder.UseSetting("ProxyConfigProvider:PollInterval", "00:00:00.200");

        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        builder.UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore", "Warning");
    }

    protected override void Dispose(bool disposing) {
        base.Dispose(disposing);

        if (!disposing)
            return;

        SqliteConnection.ClearAllPools();
        try {
            if (Directory.Exists(_databaseDirectory))
                Directory.Delete(_databaseDirectory, recursive: true);
        }
        catch (IOException) {
            // Best effort: a locked temp file must not fail the test run.
        }
        catch (UnauthorizedAccessException) {
        }
    }
}
