using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Gateway.Infrastructure.Database.Context {
    public static class DatabaseMigrator {
        public static async Task MigrateAsync<TDbContext>(
            IServiceProvider services,
            IHostEnvironment env,
            ILogger logger,
            CancellationToken ct = default)
            where TDbContext : DbContext {
            try {
                using var scope = services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<TDbContext>();

                // Seguridad: por defecto solo en Development
                if (!env.IsDevelopment()) {
                    logger.LogInformation("Database migration skipped (environment: {Env}).", env.EnvironmentName);
                    return;
                }

                EnsureSqliteDirectoryExists(db, logger);

                logger.LogInformation("Applying database migrations for {DbContext}...", typeof(TDbContext).Name);
                await db.Database.MigrateAsync(ct);
                logger.LogInformation("Database migrations applied successfully for {DbContext}.", typeof(TDbContext).Name);
            }
            catch (Exception ex) {
                logger.LogError(ex, "Database migration failed. The API will continue to start, but DB may be out of date.");
                // Si prefieres “fail fast” en dev, puedes volver a lanzar:
                // throw;
            }
        }

        /// <summary>
        /// SQLite creates the database file but not its parent folder (e.g. ./data/).
        /// Creates the folder so a fresh clone can start without a pre-existing database.
        /// </summary>
        private static void EnsureSqliteDirectoryExists(DbContext db, ILogger logger) {
            if (!db.Database.IsSqlite())
                return;

            var connectionString = db.Database.GetConnectionString();
            if (string.IsNullOrWhiteSpace(connectionString))
                return;

            var builder = new SqliteConnectionStringBuilder(connectionString);
            var dataSource = builder.DataSource;

            if (string.IsNullOrWhiteSpace(dataSource)
                || builder.Mode == SqliteOpenMode.Memory
                || dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase)
                || dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                return;

            var directory = Path.GetDirectoryName(Path.GetFullPath(dataSource));
            if (string.IsNullOrEmpty(directory) || Directory.Exists(directory))
                return;

            Directory.CreateDirectory(directory);
            logger.LogInformation("Created SQLite data directory {Directory}.", directory);
        }
    }
}
