using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using SovereignWorkshop.Server.Data;

namespace SovereignWorkshop.Server.DesignTime;

public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite("Data Source=SovereignWorkshop.db")
            .Options;

        return new ApplicationDbContext(options);
    }
}
