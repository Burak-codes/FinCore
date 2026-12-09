using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using FinCore.Application;
using FinCore.Infrastructure.Database;

namespace FinCore.Infrastructure.Identity;

public static class Registration
{
    public static IServiceCollection AddManagement(this IServiceCollection services, LocalConfiguration config)
    {
        services.AddSingleton(config);
        services.AddDbContext<FinCoreDbContext>(o => o.UseNpgsql(config.RuntimeConnection,
            p => p.MigrationsHistoryTable("__EFMigrationsHistory", "yui")));
        services.AddIdentityCore<ApplicationUser>(o =>
        {
            o.Password.RequiredLength = 12; o.Password.RequireDigit = true;
            o.Password.RequireLowercase = true; o.Password.RequireUppercase = true;
            o.Password.RequireNonAlphanumeric = true;
            o.Lockout.MaxFailedAccessAttempts = 5; o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
            o.Lockout.AllowedForNewUsers = true;
        }).AddRoles<IdentityRole<Guid>>().AddSignInManager().AddEntityFrameworkStores<FinCoreDbContext>();
        services.AddScoped<IManagement, Management>();
        services.AddScoped<IFinance, FinancialEngine>();
        services.AddSingleton<FinancialObserver>();
        services.AddScoped<IReporting, ReportingQueries>();
        services.AddSingleton<ReportingObserver>();
        services.AddScoped<DatabaseReadiness>();
        return services;
    }
}
