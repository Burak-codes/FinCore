using FinCore.Api;
using FinCore.Infrastructure.Identity;
using FinCore.Infrastructure.Database;
using System.Globalization;
using System.Text.Json;
using FinCore.Application;

// Local CLI diagnostics for delivery verification; never exposes configuration or secrets.
if (args is ["--runtime-info"])
{
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        linux = OperatingSystem.IsLinux(),
        culture = CultureInfo.CurrentCulture.Name,
        localTimezone = TimeZoneInfo.Local.Id,
        reportingTimezone = ReportRange.Istanbul.Id,
        istanbulMidnightUtc = ReportRange.Utc(new DateOnly(2024, 1, 1))
    }));
    return;
}
// Runtime-image health probe: no SDK, shell utility, secret output or migration needed.
if (args is ["--health-check"])
{
    try
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        using var response = await client.GetAsync("http://127.0.0.1:8080/api/v1/health/ready");
        Environment.ExitCode = response.IsSuccessStatusCode ? 0 : 1;
    }
    catch { Environment.ExitCode = 1; }
    return;
}
var builder = WebApplication.CreateBuilder(args.Where(x => x != "--bootstrap-admin").ToArray());
var local = Startup.Configure(builder);
var app = builder.Build();
if (local is not null)
{
    using var scope = app.Services.CreateScope();
    await LocalDatabase.Verify(scope.ServiceProvider.GetRequiredService<FinCoreDbContext>(), local.EnvironmentName);
}
if (args.Contains("--bootstrap-admin"))
{
    if (local is null) throw new InvalidOperationException("Explicit FinCore environment required.");
    await AdminBootstrap.Run(app.Services);
    Console.WriteLine("FinCore Admin bootstrap completed (credentials suppressed).");
    return;
}
Startup.Pipeline(app, local is not null);
app.Run();
public partial class Program;
