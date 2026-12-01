using Grsms.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Grsms.Tests.Infrastructure;

/// <summary>
/// 1 Dec 2026: the database a test runs on. By default an in-memory SQLite database (fast, no server). When the environment
/// variable GRSMS_TEST_MYSQL holds a MySQL connection string WITHOUT a database (e.g.
/// "server=localhost;port=3307;user=root;password=..."), every test gets its own new MySQL database instead, created from the
/// model and dropped afterwards, so the whole suite also proves the queries work on the production database engine.
/// </summary>
public sealed class TestStore : IDisposable
{
    public static string? MySqlServer => Environment.GetEnvironmentVariable("GRSMS_TEST_MYSQL") is { Length: > 0 } s ? s : null;

    private readonly SqliteConnection? _sqlite;
    private readonly string? _mysql;

    public TestStore()
    {
        if (MySqlServer is { } server)
        {
            _mysql = $"{server.TrimEnd(';')};database=grsms_t_{Guid.NewGuid():N}";
            // Built from the model (running the 70+ migrations for every test takes a minute each; the migrations themselves are
            // proven by the Docker app). The migration history is filled in so the web tests' start-up check finds nothing pending.
            using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseMySQL(_mysql).Options);
            db.Database.EnsureCreated();
            db.Database.ExecuteSqlRaw("CREATE TABLE IF NOT EXISTS `__EFMigrationsHistory` (`MigrationId` varchar(150) NOT NULL PRIMARY KEY, `ProductVersion` varchar(32) NOT NULL)");
            foreach (var id in db.Database.GetMigrations())
                db.Database.ExecuteSqlRaw("INSERT INTO `__EFMigrationsHistory` VALUES ({0}, '10.0.0')", id);
        }
        else
        {
            _sqlite = new SqliteConnection("DataSource=:memory:");
            _sqlite.Open();
            TestDatabase.CreateSchema(_sqlite);
        }
    }

    /// <summary>Replaces the MySQL registration from AddInfrastructure with this test's database (keeping the audit interceptor).</summary>
    public void Use(IServiceCollection services)
    {
        services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
        services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
        services.AddDbContext<ApplicationDbContext>((sp, o) =>
        {
            if (_mysql is not null) o.UseMySQL(_mysql);
            else o.UseSqlite(_sqlite!);
            o.AddInterceptors(sp.GetRequiredService<AuditSaveChangesInterceptor>());
        });
    }

    public void Dispose()
    {
        if (_mysql is not null)
        {
            try
            {
                using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseMySQL(_mysql).Options);
                db.Database.EnsureDeleted();
            }
            catch { /* leave it: the next clean-up removes grsms_t_* databases */ }
        }
        _sqlite?.Dispose();
    }
}
