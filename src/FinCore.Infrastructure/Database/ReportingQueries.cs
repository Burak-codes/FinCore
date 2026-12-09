using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using FinCore.Application;
using FinCore.Domain;

namespace FinCore.Infrastructure.Database;

// Inert in production; test DI can synchronize readers with real concurrent writers.
public class ReportingObserver
{
    public virtual Task Observe(string phase, FinCoreDbContext db, CancellationToken token) => Task.CompletedTask;
}

public sealed class ReportingQueries(FinCoreDbContext db, FinancialSettings settings, ReportingObserver observer) : IReporting
{
    private async Task<IDbContextTransaction> Snapshot(CancellationToken token)
    {
        db.Database.SetCommandTimeout(settings.CommandTimeoutSeconds);
        var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        try
        {
            await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", token);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('statement_timeout',{settings.CommandTimeoutSeconds + "s"},true), set_config('lock_timeout',{settings.LockTimeoutSeconds + "s"},true)", token);
            return transaction;
        }
        catch { await transaction.DisposeAsync(); throw; }
    }

    private async Task Authorize(Guid requester, bool admin, CancellationToken token)
    {
        var role = admin ? "Admin" : "Customer";
        if (!await (from membership in db.UserRoles join r in db.Roles on membership.RoleId equals r.Id
                    where membership.UserId == requester && r.Name == role select membership.UserId).AnyAsync(token))
            throw new ApplicationFailure(403, "report_access_denied");
    }
    private IQueryable<Account> Owned(Guid requester) => db.Accounts.Where(a => db.Customers.Any(c => c.Id == a.CustomerId && c.UserId == requester));
    private async Task AccountAccess(Guid account, Guid requester, bool admin, CancellationToken token)
    {
        if (!await (admin ? db.Accounts : Owned(requester)).AnyAsync(a => a.Id == account, token))
            throw new ApplicationFailure(404, "resource_not_found");
    }
    private IQueryable<FinancialRecord> Visible(Guid requester, bool admin, Guid? account)
    {
        var owned = Owned(requester);
        var query = db.Transactions.AsNoTracking().Where(t => t.Status == FinancialStatus.Success || t.Status == FinancialStatus.Failed);
        if (!admin) query = query.Where(t =>
            (t.SourceAccountId != null && owned.Any(a => a.Id == t.SourceAccountId)) ||
            (t.TargetAccountId != null && (t.Type != FinancialType.Transfer || t.Status == FinancialStatus.Success) && owned.Any(a => a.Id == t.TargetAccountId)));
        if (account.HasValue) query = query.Where(t => t.SourceAccountId == account ||
            (t.TargetAccountId == account && (admin || t.Type != FinancialType.Transfer || t.Status == FinancialStatus.Success)));
        return query;
    }
    private IQueryable<HistoryItem> Project(IQueryable<FinancialRecord> query, Guid requester, bool admin)
    {
        var owned = Owned(requester);
        return query.Select(t => new HistoryItem(t.Id, t.TransactionNumber, t.Type.ToString(),
            admin || owned.Any(a => a.Id == t.SourceAccountId) ? t.SourceAccountId : null,
            admin || owned.Any(a => a.Id == t.TargetAccountId) ? t.TargetAccountId : null,
            t.Amount, t.Currency, t.Status.ToString(), t.FailureCode, t.CreatedAt, t.CompletedAt!.Value));
    }

    public async Task<HistoryPage> History(Guid account, Guid requester, bool admin, HistoryFilter filter, CancellationToken token)
    {
        _ = filter.Page.Offset;
        await using var transaction = await Snapshot(token);
        await Authorize(requester, admin, token); await AccountAccess(account, requester, admin, token);
        var query = Visible(requester, admin, account);
        if (filter.Start.HasValue) query = query.Where(t => t.CompletedAt >= filter.Start.Value);
        if (filter.End.HasValue) query = query.Where(t => t.CompletedAt < filter.End.Value);
        if (filter.Type.HasValue) query = query.Where(t => t.Type == filter.Type.Value);
        if (filter.Minimum.HasValue) query = query.Where(t => t.Amount >= filter.Minimum.Value);
        if (filter.Maximum.HasValue) query = query.Where(t => t.Amount <= filter.Maximum.Value);
        var count = await query.LongCountAsync(token);
        IOrderedQueryable<FinancialRecord> sorted = (filter.Sort, filter.Descending) switch
        {
            ("completedAt", true) => query.OrderByDescending(t => t.CompletedAt),
            ("completedAt", false) => query.OrderBy(t => t.CompletedAt),
            ("amount", true) => query.OrderByDescending(t => t.Amount),
            ("amount", false) => query.OrderBy(t => t.Amount),
            ("type", true) => query.OrderByDescending(t => t.Type),
            ("type", false) => query.OrderBy(t => t.Type),
            _ => throw new ApplicationFailure(400, "invalid_sort")
        };
        sorted = filter.Descending ? sorted.ThenByDescending(t => t.Id) : sorted.ThenBy(t => t.Id);
        var items = await Project(sorted.Skip(filter.Page.Offset).Take(filter.Page.PageSize), requester, admin).ToListAsync(token);
        return new(items, filter.Page.PageNumber, filter.Page.PageSize, count);
    }
    public async Task<HistoryItem> Detail(Guid id, Guid requester, bool admin, CancellationToken token)
    {
        await using var transaction = await Snapshot(token); await Authorize(requester, admin, token);
        return await Project(Visible(requester, admin, null).Where(t => t.Id == id), requester, admin).SingleOrDefaultAsync(token)
            ?? throw new ApplicationFailure(404, "resource_not_found");
    }

    // All variable values are parameters. Only the three fixed grouping expressions below vary SQL.
    private const string ReportScope = """
        FROM yui."Transactions" t
        WHERE t."Status" IN ('Success','Failed') AND t."CompletedAt">=@start AND t."CompletedAt"<@end
          AND (@account IS NULL OR t."SourceAccountId"=@account OR t."TargetAccountId"=@account)
          AND (@admin OR t."Type"<>'Transfer' OR t."Status"='Success' OR t."SourceAccountId"=@account)
          AND (@admin OR EXISTS (SELECT 1 FROM yui."Accounts" a JOIN yui."Customers" c ON c."Id"=a."CustomerId" WHERE a."Id"=@account AND c."UserId"=@requester))
        """;
    private const string ReportAggregates = """
        COALESCE(sum(CASE WHEN t."Status"='Success' AND ((@account IS NULL AND t."Type"='Deposit') OR (@account IS NOT NULL AND t."TargetAccountId"=@account)) THEN t."Amount" ELSE 0 END),0)::text AS inflow,
        COALESCE(sum(CASE WHEN t."Status"='Success' AND ((@account IS NULL AND t."Type"='Withdrawal') OR (@account IS NOT NULL AND t."SourceAccountId"=@account)) THEN t."Amount" ELSE 0 END),0)::text AS outflow,
        COALESCE(sum(CASE WHEN t."Status"='Success' AND t."Type"='Transfer' THEN t."Amount" ELSE 0 END),0)::text AS internal,
        count(*) FILTER (WHERE t."Status"='Success') AS successes,
        count(*) FILTER (WHERE t."Status"='Failed') AS failures
        """;

    public async Task<SummaryReport> Summary(Guid? account, Guid requester, bool admin, ReportRange range, CancellationToken token)
    {
        if (!account.HasValue && !admin) throw new ApplicationFailure(403, "report_access_denied");
        await using var transaction = await Snapshot(token); await Authorize(requester, admin, token);
        if (account.HasValue) await AccountAccess(account.Value, requester, admin, token);
        await using var command = Command("/* yui_report_summary */ SELECT " + ReportAggregates + "\n" + ReportScope);
        ReportParameters(command, account, requester, admin, range);
        ReportTotals totals;
        await using (var reader = await Read(command, token)) { await reader.ReadAsync(token); totals = Totals(reader); }
        await observer.Observe("summary_aggregate_read", db, token);
        return new(range.StartDate, range.EndDate, "Europe/Istanbul", totals);
    }
    public async Task<GroupedReport> Grouped(string period, Guid requester, ReportRange range, CancellationToken token)
    {
        var truncation = period switch { "daily" => "'day'", "weekly" => "'week'", "monthly" => "'month'", _ => throw new ApplicationFailure(400, "invalid_report_period") };
        var buckets = range.Buckets(period).ToArray();
        await using var transaction = await Snapshot(token); await Authorize(requester, true, token);
        // The value comes exclusively from the literal allowlist, never from raw query text.
        var sql = "/* yui_report_grouped */ SELECT date_trunc(" + truncation + ",t.\"CompletedAt\" AT TIME ZONE 'Europe/Istanbul')::date AS period, " + ReportAggregates + "\n" + ReportScope + " GROUP BY 1 ORDER BY 1";
        await using var command = Command(sql); ReportParameters(command, null, requester, true, range);
        var rows = new Dictionary<DateOnly, ReportTotals>();
        await using (var reader = await Read(command, token))
            while (await reader.ReadAsync(token)) rows.Add(reader.GetFieldValue<DateOnly>(0), Totals(reader, 1));
        var zero = new ReportTotals(0, 0, 0, 0, 0);
        return new(range.StartDate, range.EndDate, "Europe/Istanbul", period, buckets.Select(b => new PeriodReport(b, rows.GetValueOrDefault(b, zero))).ToArray());
    }

    public async Task<ReconciliationReport> Reconcile(Guid? account, Guid requester, QueryPage page, CancellationToken token)
    {
        _ = page.Offset; await using var transaction = await Snapshot(token); await Authorize(requester, true, token);
        if (account.HasValue) await AccountAccess(account.Value, requester, true, token);
        return await ReconcileSnapshot(account, page, token);
    }

    // Shared actual SQL path also used by the isolated migration-transaction discrepancy test.
    // Production calls only via Reconcile's Admin gate and READ ONLY REPEATABLE READ boundary.
    internal async Task<ReconciliationReport> ReconcileSnapshot(Guid? account, QueryPage page, CancellationToken token)
    {
        await using var totalCommand = Command("""
            /* yui_reconcile_totals */
            WITH expected AS (
                SELECT a."Id", a."Balance" AS actual, COALESCE(m.movement,0) AS expected
                FROM yui."Accounts" a LEFT JOIN LATERAL (
                    SELECT sum(CASE WHEN t."TargetAccountId"=a."Id" THEN t."Amount" ELSE 0 END - CASE WHEN t."SourceAccountId"=a."Id" THEN t."Amount" ELSE 0 END) AS movement
                    FROM yui."Transactions" t WHERE t."Status"='Success' AND (t."SourceAccountId"=a."Id" OR t."TargetAccountId"=a."Id")
                ) m ON true WHERE @account IS NULL OR a."Id"=@account
            ), totals AS (
                SELECT count(*) AS count,count(*) FILTER(WHERE actual<>expected) AS mismatches,
                       COALESCE(sum(actual),0) AS actual,COALESCE(sum(expected),0) AS expected FROM expected
            ), external AS (
                SELECT COALESCE(sum(CASE WHEN "Type"='Deposit' THEN "Amount" WHEN "Type"='Withdrawal' THEN -"Amount" ELSE 0 END),0) AS expected
                FROM yui."Transactions" WHERE @account IS NULL AND "Status"='Success'
            )
            SELECT totals.count,totals.mismatches,totals.actual::text,
                (CASE WHEN @account IS NULL THEN external.expected ELSE totals.expected END)::text,
                (totals.actual-CASE WHEN @account IS NULL THEN external.expected ELSE totals.expected END)::text,transaction_timestamp()
            FROM totals CROSS JOIN external
            """);
        AddAccount(totalCommand, account);
        long count; long mismatches; decimal actual; decimal expected; decimal difference; DateTime snapshot;
        await using (var reader = await Read(totalCommand, token))
        {
            await reader.ReadAsync(token); count = reader.GetInt64(0); mismatches = reader.GetInt64(1);
            actual = AggregateMoney.FromDatabase(reader.GetString(2)); expected = AggregateMoney.FromDatabase(reader.GetString(3));
            difference = AggregateMoney.FromDatabase(reader.GetString(4)); snapshot = reader.GetDateTime(5);
        }
        await observer.Observe("reconciliation_totals_read", db, token);
        await using var pageCommand = Command("""
            /* yui_reconcile_page */
            SELECT a."Id",a."Balance",COALESCE(m.movement,0)::text,(a."Balance"-COALESCE(m.movement,0))::text
            FROM (SELECT "Id","Balance" FROM yui."Accounts" WHERE @account IS NULL OR "Id"=@account ORDER BY "Id" OFFSET @offset LIMIT @limit) a
            LEFT JOIN LATERAL (
                SELECT sum(CASE WHEN t."TargetAccountId"=a."Id" THEN t."Amount" ELSE 0 END - CASE WHEN t."SourceAccountId"=a."Id" THEN t."Amount" ELSE 0 END) AS movement
                FROM yui."Transactions" t WHERE t."Status"='Success' AND (t."SourceAccountId"=a."Id" OR t."TargetAccountId"=a."Id")
            ) m ON true ORDER BY a."Id"
            """);
        AddAccount(pageCommand, account); pageCommand.Parameters.AddWithValue("offset", page.Offset); pageCommand.Parameters.AddWithValue("limit", page.PageSize);
        var items = new List<ReconciledAccount>();
        await using (var reader = await Read(pageCommand, token))
            while (await reader.ReadAsync(token))
            {
                var balance = reader.GetDecimal(1); var reconstructed = AggregateMoney.FromDatabase(reader.GetString(2));
                var delta = AggregateMoney.FromDatabase(reader.GetString(3)); items.Add(new(reader.GetGuid(0), balance, reconstructed, delta, delta == 0));
            }
        return new(snapshot, page.PageNumber, page.PageSize, count, mismatches, actual, expected, difference, mismatches == 0 && difference == 0, items);
    }

    private NpgsqlCommand Command(string sql) => new(sql, (NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)db.Database.CurrentTransaction!.GetDbTransaction()) { CommandTimeout = settings.CommandTimeoutSeconds };
    private static async Task<NpgsqlDataReader> Read(NpgsqlCommand command, CancellationToken token)
    {
        try { return await command.ExecuteReaderAsync(token); }
        catch (PostgresException error) when (error.SqlState == "22003") { throw new ApplicationFailure(422, "aggregate_overflow"); }
    }
    private static void AddAccount(NpgsqlCommand command, Guid? account) => command.Parameters.AddWithValue("account", NpgsqlDbType.Uuid, (object?)account ?? DBNull.Value);
    private static void ReportParameters(NpgsqlCommand command, Guid? account, Guid requester, bool admin, ReportRange range)
    {
        AddAccount(command, account); command.Parameters.AddWithValue("requester", requester); command.Parameters.AddWithValue("admin", admin);
        command.Parameters.AddWithValue("start", range.StartUtc); command.Parameters.AddWithValue("end", range.EndUtc);
    }
    private static ReportTotals Totals(NpgsqlDataReader reader, int offset = 0)
        => new(AggregateMoney.FromDatabase(reader.GetString(offset)), AggregateMoney.FromDatabase(reader.GetString(offset + 1)),
            AggregateMoney.FromDatabase(reader.GetString(offset + 2)), reader.GetInt64(offset + 3), reader.GetInt64(offset + 4));
}
