using Microsoft.EntityFrameworkCore;

namespace FinCore.Infrastructure.Database;
public sealed class FinCoreDatabaseIdentityException() : InvalidOperationException("Refusing mismatched YUI database identity.");
public static class LocalDatabase
{
    public static async Task Verify(FinCoreDbContext db, string environment)
    {
        if (environment is not ("dev" or "test" or "delivery")) throw new InvalidOperationException("Invalid local environment.");
        var name = $"yui_{environment}"; var role = $"{name}_runtime"; var marker = $"{name}-foundation-v1";
        var match = await db.Database.SqlQuery<bool>($"SELECT current_database() = {name} AND current_user = {role} AND marker = {marker} AS \"Value\" FROM yui_environment.identity WHERE database_name = current_database() ").SingleOrDefaultAsync();
        if (!match) throw new FinCoreDatabaseIdentityException();
    }
}
