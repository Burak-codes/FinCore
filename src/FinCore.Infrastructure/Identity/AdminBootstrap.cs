using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using FinCore.Infrastructure.Database;
namespace FinCore.Infrastructure.Identity;
public static class AdminBootstrap
{
    public static async Task Run(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var config = scope.ServiceProvider.GetRequiredService<LocalConfiguration>();
        var db = scope.ServiceProvider.GetRequiredService<FinCoreDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        foreach (var role in new[] { "Admin", "Customer" })
            if (!await roles.RoleExistsAsync(role) && !(await roles.CreateAsync(new IdentityRole<Guid> { Id = Guid.NewGuid(), Name = role })).Succeeded)
                throw new InvalidOperationException("Bootstrap role creation failed.");
        var directory = Path.Combine(config.Root, ".local", "secrets");
        var username = File.ReadAllText(Path.Combine(directory, $"{config.EnvironmentName}-admin-login")).Trim();
        var existing = await users.FindByNameAsync(username);
        if (existing is not null)
        {
            var actual = await users.GetRolesAsync(existing);
            if (actual.Count != 1 || actual[0] != "Admin") throw new InvalidOperationException("Bootstrap identity conflict.");
        }
        else
        {
            var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = username, LockoutEnabled = true };
            var password = File.ReadAllText(Path.Combine(directory, $"{config.EnvironmentName}-admin-password")).Trim();
            if (!(await users.CreateAsync(user, password)).Succeeded || !(await users.AddToRoleAsync(user, "Admin")).Succeeded)
                throw new InvalidOperationException("Bootstrap identity creation failed.");
        }
        await transaction.CommitAsync();
    }
}
