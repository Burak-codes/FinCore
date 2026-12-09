using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FinCore.Infrastructure.Database;

public sealed class DesignFactory : IDesignTimeDbContextFactory<FinCoreDbContext>
{
    // Used only to generate/review migrations; never reads credentials or connects.
    public FinCoreDbContext CreateDbContext(string[] args)
        => new(new DbContextOptionsBuilder<FinCoreDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=5434;Database=yui_test;Username=yui_test_migration",
                x => x.MigrationsHistoryTable("__EFMigrationsHistory", "yui")).Options);
}
