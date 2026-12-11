using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;

namespace Gateway.Infrastructure.Identity;

public static class IdentitySeed {
    public const string DefaultAdminUserName = "admin";
    public const string DefaultAdminPassword = "Pass_1234";
    public const string DefaultAdminEmail = "admin@local";

    /// <summary>
    /// Seeds the default roles and the bootstrap admin user.
    /// Admin credentials are read from the "Seed:Admin" configuration section;
    /// the built-in defaults are intended for local development only.
    /// </summary>
    public static Task SeedAsync(
        UserManager<ApplicationUser> userManager,
        RoleManager<IdentityRole<Guid>> roleManager,
        IConfiguration config) {
        var section = config.GetSection("Seed:Admin");

        return SeedAsync(
            userManager,
            roleManager,
            adminUser: NonEmptyOr(section["UserName"], DefaultAdminUserName),
            adminPass: NonEmptyOr(section["Password"], DefaultAdminPassword),
            adminEmail: NonEmptyOr(section["Email"], DefaultAdminEmail));
    }

    public static async Task SeedAsync(
        UserManager<ApplicationUser> userManager,
        RoleManager<IdentityRole<Guid>> roleManager,
        string adminUser = DefaultAdminUserName,
        string adminPass = DefaultAdminPassword,
        string adminEmail = DefaultAdminEmail) {
        var roles = new[] { "gateway_user", "admin" };

        foreach (var role in roles) {
            if (!await roleManager.RoleExistsAsync(role))
                await roleManager.CreateAsync(new IdentityRole<Guid>(role));
        }

        var existing = await userManager.FindByNameAsync(adminUser);
        if (existing is null) {
            var user = new ApplicationUser {
                Id = Guid.NewGuid(),
                UserName = adminUser,
                Email = adminEmail,
                EmailConfirmed = true
            };

            var created = await userManager.CreateAsync(user, adminPass);
            if (created.Succeeded) {
                await userManager.AddToRoleAsync(user, "admin");
                await userManager.AddToRoleAsync(user, "gateway_user");
            }
        }
    }

    private static string NonEmptyOr(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value;
}
