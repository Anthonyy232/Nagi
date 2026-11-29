using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Nagi.Core.Data;

public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<MusicDbContext>
{
    public MusicDbContext CreateDbContext(string[] args)
    {
        // model only; the app migrates its own database
        var optionsBuilder = new DbContextOptionsBuilder<MusicDbContext>();
        optionsBuilder.UseSqlite("Data Source=:memory:");
        return new MusicDbContext(optionsBuilder.Options);
    }
}
