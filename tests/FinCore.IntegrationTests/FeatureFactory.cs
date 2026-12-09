using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using FinCore.Application;
using FinCore.Domain;
using FinCore.Infrastructure.Database;
namespace FinCore.IntegrationTests;

internal sealed class FeatureFactory(FinancialObserver? observer = null, FinancialSettings? financialSettings = null,
    ReportingObserver? reportingObserver = null, TimeProvider? clock = null,
    Action<IServiceCollection>? extraServices = null) : WebApplicationFactory<Program>
{
    internal static string Root
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FinCore.slnx"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("Root missing.");
        }
    }
    internal readonly CapturedLogs Logs = new();
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Yui:Environment", "test"); builder.UseSetting("Yui:Root", Root);
        if (financialSettings is not null)
        {
            builder.UseSetting("Finance:LockTimeoutSeconds", financialSettings.LockTimeoutSeconds.ToString());
            builder.UseSetting("Finance:CommandTimeoutSeconds", financialSettings.CommandTimeoutSeconds.ToString());
            builder.UseSetting("Finance:RequestsPerMinute", financialSettings.RequestsPerMinute.ToString());
        }
        builder.ConfigureLogging(logging => { logging.ClearProviders(); logging.AddProvider(Logs); });
        builder.ConfigureServices(services => services.AddDbContext<FinCoreDbContext>(options => options.AddInterceptors(new CustomerFailure())));
        if (reportingObserver is not null) builder.ConfigureServices(services =>
        { services.RemoveAll<ReportingObserver>(); services.AddSingleton(reportingObserver); });
        if (clock is not null) builder.ConfigureServices(services =>
        { services.RemoveAll<TimeProvider>(); services.AddSingleton(clock); });
        if (observer is not null) builder.ConfigureServices(services =>
        {
            services.RemoveAll<FinancialObserver>(); services.AddSingleton(observer);
            // A bounded pool leaves room on the existing PG max_connections=100 cluster.
            // 100 HTTP operations are in flight; up to 32 physical DB sessions execute concurrently.
            services.AddDbContext<FinCoreDbContext>((provider, options) => options.UseNpgsql(
                new NpgsqlConnectionStringBuilder(provider.GetRequiredService<FinCore.Infrastructure.Identity.LocalConfiguration>().RuntimeConnection)
                { MaxPoolSize = 32, ApplicationName = "YuiFinancialTests", Timeout = 60 }.ConnectionString));
        });
        if (extraServices is not null) builder.ConfigureServices(extraServices);
    }
    private sealed class CustomerFailure : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<Customer>().Any(x => x.State == EntityState.Added && x.Entity.FirstName == "ForceInternalError"))
                throw new InvalidOperationException("Synthetic provider failure; internal diagnostic.");
            if (eventData.Context!.ChangeTracker.Entries<Customer>().Any(x => x.State == EntityState.Added && x.Entity.FirstName == "ForceRollback"))
                throw new ApplicationFailure(409, "synthetic_atomicity_failure");
            return ValueTask.FromResult(result);
        }
    }
}
internal sealed class CapturedLogs : ILoggerProvider
{
    internal ConcurrentQueue<string> Entries { get; } = new();
    public ILogger CreateLogger(string categoryName) => new Capture(Entries);
    public void Dispose() { }
    private sealed class Capture(ConcurrentQueue<string> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> formatter)
            => entries.Enqueue(formatter(state, error));
    }
}
