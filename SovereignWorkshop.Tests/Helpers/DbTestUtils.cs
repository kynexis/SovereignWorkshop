using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Librarian.Data;

namespace SovereignWorkshop.Tests.Helpers;

/// <summary>
/// Utility class for creating in-memory DbContext instances for testing.
/// It manages a single Sqlite connection to ensure the database persists across different repository/service instances in a single test.
/// </summary>
public static class DbTestUtils
{
    public static DbContextOptions<T> CreateOptions<T>(SqliteConnection connection) where T : DbContext
    {
        return new DbContextOptionsBuilder<T>()
            .UseSqlite(connection)
            .Options;
    }

    public static ApplicationDbContext CreateApplicationDbContext(SqliteConnection connection)
    {
        var options = CreateOptions<ApplicationDbContext>(connection);
        var db = new ApplicationDbContext(options);
        db.Database.EnsureCreated();
        return db;
    }

    public static LibrarianDbContext CreateLibrarianDbContext(SqliteConnection connection)
    {
        var options = CreateOptions<LibrarianDbContext>(connection);
        var db = new LibrarianDbContext(options);
        db.Database.EnsureCreated();
        return db;
    }
}