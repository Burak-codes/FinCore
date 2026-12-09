using System.Data;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using FinCore.Application;
using FinCore.Domain;
using FinCore.Infrastructure.Database;

namespace FinCore.IntegrationTests;

[CollectionDefinition("Reporting")]
public sealed class ReportingCollection;

internal static class ReportingData
{
    // Historical/future empty years isolate system-wide expected totals without cleanup.
    // Repeated runs find another empty range; no old financial records are changed/deleted.
    internal static async Task<int> EmptyYear(bool leap = false)
    {
        await using var connection=await TestDatabase.OpenVerifiedAsync();
        for(var i=0;i<100;i++)
        {
            var year=RandomNumberGenerator.GetInt32(2101,8000);
            if(leap && !DateTime.IsLeapYear(year)) continue;
            await using var command=new NpgsqlCommand("SELECT NOT EXISTS (SELECT 1 FROM yui.\"Transactions\" WHERE \"CompletedAt\">=@start AND \"CompletedAt\"<@end)",connection);
            command.Parameters.AddWithValue("start",new DateTime(year,1,1,0,0,0,DateTimeKind.Utc).AddDays(-1));
            command.Parameters.AddWithValue("end",new DateTime(year+1,1,1,0,0,0,DateTimeKind.Utc).AddDays(1));
            if(await command.ExecuteScalarAsync() is true) return year;
        }
        throw new InvalidOperationException("No isolated empty reporting year found.");
    }
    internal static DateTime Utc(int year,int month,int day,int hour=0,int minute=0,int second=0)
        => new DateTime(year,month,day,hour,minute,second,DateTimeKind.Utc).AddHours(-3);
    internal static string Dates(int year,int month=1,int day=1,int days=1)
    {
        var start=new DateOnly(year,month,day); return $"startDate={start:yyyy-MM-dd}&endDate={start.AddDays(days):yyyy-MM-dd}";
    }
    internal static async Task<Guid> Seed(FinanceHarness h,FinancialType type,decimal amount,DateTime completed,
        bool other=false,string? failure=null,Guid? sourceOverride=null,Guid? targetOverride=null,DateTime? created=null)
    {
        Guid? source=type==FinancialType.Deposit ? null : sourceOverride??(other ? h.AccountB.Id : h.AccountA.Id);
        Guid? target=type==FinancialType.Withdrawal ? null : targetOverride??(type==FinancialType.Transfer ? (other ? h.AccountA.Id : h.AccountB.Id) : (other ? h.AccountB.Id : h.AccountA.Id));
        var request=new FinancialRequest(type,source,target,amount,"TRY"); var id=Guid.NewGuid();
        await using var connection=await TestDatabase.OpenVerifiedAsync();
        await using var tx=await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await using(var timeout=new NpgsqlCommand("SET LOCAL lock_timeout='30s'; SET LOCAL statement_timeout='60s'",connection,tx)) await timeout.ExecuteNonQueryAsync();
        await using(var insert=new NpgsqlCommand("""
            INSERT INTO yui."Transactions" ("Id","TransactionNumber","Type","SourceAccountId","TargetAccountId","Amount","Currency","RequesterId","IdempotencyKey","Fingerprint","CreatedAt")
            VALUES (@id,@number,@type,@source,@target,@amount,'TRY',@requester,@key,@fingerprint,@created)
            """,connection,tx))
        {
            insert.Parameters.AddWithValue("id",id); insert.Parameters.AddWithValue("number",Guid.NewGuid()); insert.Parameters.AddWithValue("type",type.ToString());
            insert.Parameters.AddWithValue("source",NpgsqlDbType.Uuid,(object?)source??DBNull.Value); insert.Parameters.AddWithValue("target",NpgsqlDbType.Uuid,(object?)target??DBNull.Value);
            insert.Parameters.AddWithValue("amount",amount); insert.Parameters.AddWithValue("requester",other ? h.UserB : h.UserA);
            insert.Parameters.AddWithValue("key",h.Prefix+Guid.NewGuid().ToString("N")); insert.Parameters.AddWithValue("fingerprint",request.Fingerprint);
            insert.Parameters.AddWithValue("created",created??completed); await insert.ExecuteNonQueryAsync();
        }
        var ids=new[]{source,target}.Where(x=>x.HasValue).Select(x=>x!.Value).ToArray();
        await using(var locks=new NpgsqlCommand("SELECT 1 FROM yui.\"Accounts\" WHERE \"Id\"=ANY(@ids) ORDER BY \"Id\" FOR UPDATE",connection,tx))
        {locks.Parameters.AddWithValue("ids",ids); await locks.ExecuteNonQueryAsync();}
        if(failure is null)
            foreach(var account in new[]{source,target}.Where(x=>x.HasValue))
            {
                await using var leg=new NpgsqlCommand("SELECT yui.apply_financial_leg(@id,@account)",connection,tx);
                leg.Parameters.AddWithValue("id",id); leg.Parameters.AddWithValue("account",account!.Value); await leg.ExecuteNonQueryAsync();
            }
        await using(var finish=new NpgsqlCommand("UPDATE yui.\"Transactions\" SET \"Status\"=@status,\"FailureCode\"=@failure,\"HttpStatus\"=@http,\"CompletedAt\"=@completed WHERE \"Id\"=@id",connection,tx))
        {
            finish.Parameters.AddWithValue("id",id); finish.Parameters.AddWithValue("status",failure is null ? "Success" : "Failed");
            finish.Parameters.AddWithValue("failure",NpgsqlDbType.Varchar,(object?)failure??DBNull.Value); finish.Parameters.AddWithValue("http",failure is null ? 200 : 409);
            finish.Parameters.AddWithValue("completed",completed); await finish.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync(); return id;
    }
    internal static async Task<NpgsqlConnection> OpenMigrationVerified()
    {
        TestDatabase.Validate("127.0.0.1",5434,"yui_test","yui_test_runtime");
        var builder=new NpgsqlConnectionStringBuilder(TestDatabase.ConnectionString())
        {Username="yui_test_migration",Password=FinanceHarness.Secret("test-migration"),ApplicationName="YuiReportingDiscrepancyTest"};
        var connection=new NpgsqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync();
            await using var guard=new NpgsqlCommand("SELECT current_database()='yui_test' AND current_user='yui_test_migration' AND marker='yui_test-foundation-v1' FROM yui_environment.identity WHERE database_name=current_database()",connection);
            if(await guard.ExecuteScalarAsync() is not true) throw new DatabaseIdentityMismatchException();
            return connection;
        }
        catch {await connection.DisposeAsync(); throw new DatabaseConnectionVerificationException();}
    }
    internal static FinCoreDbContext Context(NpgsqlConnection connection)
        => new(new DbContextOptionsBuilder<FinCoreDbContext>().UseNpgsql(connection).Options);
    internal static async Task<ReconciliationReport> Discrepancy(FinanceHarness h)
    {
        await using var connection=await OpenMigrationVerified(); await using var tx=await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        try
        {
            await using(var inject=new NpgsqlCommand("UPDATE yui.\"Accounts\" SET \"Balance\"=\"Balance\"+7 WHERE \"Id\"=@id",connection,tx))
            {inject.Parameters.AddWithValue("id",h.AccountA.Id); Assert.Equal(1,await inject.ExecuteNonQueryAsync());}
            await using var db=Context(connection); await db.Database.UseTransactionAsync(tx);
            var query=new ReportingQueries(db,new(30,60,1000),new ReportingObserver());
            var report=await query.ReconcileSnapshot(h.AccountA.Id,new(),CancellationToken.None);
            await using var unchanged=new NpgsqlCommand("SELECT \"Balance\" FROM yui.\"Accounts\" WHERE \"Id\"=@id",connection,tx);
            unchanged.Parameters.AddWithValue("id",h.AccountA.Id); Assert.Equal(report.TotalActualBalance,await unchanged.ExecuteScalarAsync());
            return report;
        }
        finally {await tx.RollbackAsync();}
    }
}

internal sealed class TestReportingObserver:ReportingObserver
{
    internal Func<string,FinCoreDbContext,CancellationToken,Task>? Callback {get;set;}
    public override Task Observe(string phase,FinCoreDbContext db,CancellationToken token)=>Callback?.Invoke(phase,db,token)??Task.CompletedTask;
}
internal sealed class FixedReportingClock(DateTimeOffset now):TimeProvider
{
    public override DateTimeOffset GetUtcNow()=>now;
}
