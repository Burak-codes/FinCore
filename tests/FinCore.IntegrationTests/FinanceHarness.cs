using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using FinCore.Application;
using FinCore.Domain;
using FinCore.Infrastructure.Database;

namespace FinCore.IntegrationTests;

internal sealed class FinanceHarness : IDisposable
{
    internal FeatureFactory Factory { get; }
    internal HttpClient Admin { get; private set; } = null!;
    internal HttpClient A { get; private set; } = null!;
    internal HttpClient B { get; private set; } = null!;
    internal Guid UserA { get; private set; }
    internal Guid UserB { get; private set; }
    internal AccountView AccountA { get; private set; } = null!;
    internal AccountView AccountB { get; private set; } = null!;
    internal string Prefix { get; } = Guid.NewGuid().ToString("N");
    private FinanceHarness(FinancialObserver observer, FinancialSettings settings, ReportingObserver? reportingObserver, TimeProvider? clock)
        => Factory = new(observer, settings, reportingObserver, clock);

    internal static async Task<FinanceHarness> Create(FinancialObserver? observer = null, FinancialSettings? settings = null,
        ReportingObserver? reportingObserver = null, TimeProvider? clock = null)
    {
        var h = new FinanceHarness(observer ?? new FinancialObserver(), settings ?? new(30, 60, 1000), reportingObserver, clock);
        try
        {
            h.Admin = await h.Login(Secret("test-admin-login"), Secret("test-admin-password"));
            (h.A, h.UserA) = await h.Customer(); (h.B, h.UserB) = await h.Customer();
            h.AccountA = await h.NewAccount(h.A); h.AccountB = await h.NewAccount(h.B);
            return h;
        }
        catch { h.Dispose(); throw; }
    }
    internal static string Secret(string name) => File.ReadAllText(Path.Combine(FeatureFactory.Root, ".local", "secrets", name)).Trim();
    private async Task<HttpClient> Login(string username, string password)
    {
        var client = Factory.CreateClient(); client.Timeout = TimeSpan.FromMinutes(3);
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { username, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", (await response.Content.ReadFromJsonAsync<LoginResult>())!.AccessToken);
        return client;
    }
    private async Task<(HttpClient Client, Guid User)> Customer()
    {
        var username = "finance-" + Guid.NewGuid().ToString("N"); var password = "Aa1!" + Guid.NewGuid().ToString("N");
        var response = await Admin.PostAsJsonAsync("/api/v1/customers", new { username, password, firstName = "Synthetic", lastName = "Finance" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var scope = Factory.Services.CreateScope();
        var id = await scope.ServiceProvider.GetRequiredService<FinCoreDbContext>().Users.Where(x => x.UserName == username).Select(x => x.Id).SingleAsync();
        return (await Login(username, password), id);
    }
    internal async Task<AccountView> NewAccount(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/v1/accounts", new { });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountView>())!;
    }
    internal Task<HttpResponseMessage> Send(string operation, decimal amount, string key, HttpClient? client = null, Guid? source = null, Guid? target = null)
        => Raw(operation, amount.ToString(System.Globalization.CultureInfo.InvariantCulture), key, client, source, target);
    internal Task<HttpResponseMessage> Raw(string operation, string rawAmount, string? key, HttpClient? client = null, Guid? source = null, Guid? target = null, string currency = "TRY")
    {
        using var number = JsonDocument.Parse(rawAmount);
        object body = operation == "transfer"
            ? new { sourceAccountId = source ?? AccountA.Id, targetAccountId = target ?? AccountB.Id, amount = number.RootElement.Clone(), currency }
            : new { accountId = source ?? AccountA.Id, amount = number.RootElement.Clone(), currency };
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transactions/" + operation) { Content = JsonContent.Create(body) };
        if (key is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        return (client ?? A).SendAsync(request);
    }
    internal async Task<FinancialResult> Success(string operation, decimal amount, string? key = null, HttpClient? client = null, Guid? source = null, Guid? target = null)
    {
        using var response = await Send(operation, amount, key ?? Prefix + Guid.NewGuid().ToString("N"), client, source, target);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<FinancialResult>())!;
    }
    internal static async Task<string?> Code(HttpResponseMessage response)
    {
        using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("code").GetString();
    }
    internal async Task<decimal> Balance(Guid id)
    {
        using var scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FinCoreDbContext>().Accounts.Where(x => x.Id == id).Select(x => x.Balance).SingleAsync();
    }
    internal async Task<List<FinancialRecord>> Records(string key, bool prefix = false)
    {
        using var scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FinCoreDbContext>().Transactions.AsNoTracking()
            .Where(x => prefix ? x.IdempotencyKey.StartsWith(key) : x.IdempotencyKey == key).ToListAsync();
    }
    internal async Task Reconcile()
    {
        await using var connection = await TestDatabase.OpenVerifiedAsync();
        await using var command = new NpgsqlCommand("""
            SELECT NOT EXISTS (
                SELECT 1 FROM yui."Accounts" a
                LEFT JOIN LATERAL (
                    SELECT COALESCE(sum(CASE WHEN t."TargetAccountId"=a."Id" THEN t."Amount" ELSE 0 END
                        - CASE WHEN t."SourceAccountId"=a."Id" THEN t."Amount" ELSE 0 END),0) AS movement
                    FROM yui."Transactions" t WHERE t."Status"='Success'
                      AND (t."SourceAccountId"=a."Id" OR t."TargetAccountId"=a."Id")
                ) totals ON true
                WHERE a."Id" = ANY(@ids) AND a."Balance" <> totals.movement)
            """, connection);
        command.Parameters.AddWithValue("ids", new[] { AccountA.Id, AccountB.Id });
        Assert.Equal(true, await command.ExecuteScalarAsync());
    }
    public void Dispose() { A?.Dispose(); B?.Dispose(); Admin?.Dispose(); Factory.Dispose(); }
}

internal sealed class TestFinancialObserver : FinancialObserver
{
    internal Func<string, FinCoreDbContext, FinancialRequest, string, int, CancellationToken, Task>? Callback { get; set; }
    public override Task Observe(string phase, FinCoreDbContext db, FinancialRequest request, string key, int attempt, CancellationToken token)
        => Callback?.Invoke(phase, db, request, key, attempt, token) ?? Task.CompletedTask;
}
