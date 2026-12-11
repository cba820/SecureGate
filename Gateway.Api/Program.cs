using Gateway.Api.Auth;
using Gateway.Api.Endpoints;
using Gateway.Api.Observability;
using Gateway.Api.Proxy;
using Gateway.Infrastructure;
using Gateway.Infrastructure.Database.Context;
using Gateway.Infrastructure.Identity;
using Gateway.Infrastructure.ProxyConfig;
using Microsoft.AspNetCore.Identity;

var builder = WebApplication.CreateBuilder(args);

// Controllers (para Admin endpoints con controladores)
builder.Services.AddControllers();

// Swagger / OpenAPI
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Config separada de YARP
builder.Configuration.AddJsonFile("reverseproxy.json", optional: false, reloadOnChange: true);

// JWT
builder.Services.AddJwtAuth(builder.Configuration);

// YARP
builder.Services.AddGatewayProxy(builder.Configuration);

// DependencyInjection de la base de datos (DbContext, repositorios, etc.)
builder.Services.AddGatewayInfrastructure(builder.Configuration);

// Logging middleware
builder.Services.AddGatewayTransactionLogging(builder.Configuration);

var app = builder.Build();

var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");

// Auto-migrate (solo Development por defecto)
await DatabaseMigrator.MigrateAsync<GatewayDbContext>(
    app.Services,
    app.Environment,
    logger,
    app.Lifetime.ApplicationStopping
);

// Swagger (MVP)
app.UseSwagger();
app.UseSwaggerUI();

// Si quieres forzar HTTPS, mantenlo (en algunos escenarios de dev puede molestar)
// app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

app.UseGatewayTransactionLogging();

// ✅ Minimal endpoints existentes (NO se rompen)
app.MapAuthEndpoints();
app.MapGatewayProxyEndpoints();

// ✅ Controllers (Admin endpoints /_admin/*)
app.MapControllers();

using (var scope = app.Services.CreateScope()) {
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
    await IdentitySeed.SeedAsync(userManager, roleManager, app.Configuration);
    await ProxyConfigSeeder.SeedDefaultProxyConfigAsync(
    app.Services,
    logger,
    app.Lifetime.ApplicationStopping
);
}

app.Run();

// Exposes the implicit Program class to integration tests (WebApplicationFactory<Program>).
public partial class Program { }
