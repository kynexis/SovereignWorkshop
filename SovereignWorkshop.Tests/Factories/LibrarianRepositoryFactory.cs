using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;

namespace SovereignWorkshop.Tests.Factories;

public static class LibrarianRepositoryFactory
{
    public static LibrarianRepository Create(out LibrarianDbContext db)
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open(); // keep connection open for lifetime of in-memory DB

        var options = new DbContextOptionsBuilder<LibrarianDbContext>()
            .UseSqlite(connection)
            .Options;

        db = new LibrarianDbContext(options);
        db.Database.EnsureCreated();

        return new LibrarianRepository(db);
    }
}