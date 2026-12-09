using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using FinCore.Application;
using FinCore.Domain;
using FinCore.Infrastructure.Database;

namespace FinCore.IntegrationTests;

[Trait("Category", "Financial")]
public sealed class FinancialAtomicityTests
{
    [Fact]
    public async Task ApprovedLockAndCommandTimeoutsAreBoundedAndLeaveNoFinancialEffects()
    {
        var observer=new TestFinancialObserver(); using var h=await FinanceHarness.Create(observer,new(5,15,60));
        await using var connection=await TestDatabase.OpenVerifiedAsync(); await using var tx=await connection.BeginTransactionAsync();
        await using(var hold=new NpgsqlCommand("SELECT 1 FROM yui.\"Accounts\" WHERE \"Id\"=@id FOR UPDATE",connection,tx))
        {hold.Parameters.AddWithValue("id",h.AccountA.Id); await hold.ExecuteNonQueryAsync();}
        var contexts=new List<Guid>();
        observer.Callback=async (phase,db,r,key,attempt,token)=>
        {
            if(key!=h.Prefix || phase!="before_reservation") return;
            contexts.Add(db.ContextId.InstanceId);
            var values=await db.Database.SqlQueryRaw<string>("SELECT current_setting('lock_timeout') || '/' || current_setting('statement_timeout') AS \"Value\"").SingleAsync(token);
            Assert.Equal("5s/15s",values); Assert.Equal(15,db.Database.GetCommandTimeout());
        };
        using var response=await h.Send("deposit",1,h.Prefix).WaitAsync(TimeSpan.FromSeconds(50));
        Assert.Equal(HttpStatusCode.ServiceUnavailable,response.StatusCode); Assert.Equal("financial_temporarily_unavailable",await FinanceHarness.Code(response));
        Assert.Equal(3,contexts.Count); Assert.Equal(3,contexts.Distinct().Count()); Assert.Empty(await h.Records(h.Prefix));
        await tx.RollbackAsync(); Assert.Equal(0m,await h.Balance(h.AccountA.Id));
        observer.Callback=null; await h.Success("deposit",1,h.Prefix); await h.Reconcile();
    }
    [Theory]
    [InlineData("after_debit")][InlineData("after_credit")][InlineData("before_commit")]
    public async Task TechnicalFaultAfterRealWritesRollsBackBothBalancesAndRecord(string phase)
    {
        var observer=new TestFinancialObserver(); using var h=await FinanceHarness.Create(observer);
        await h.Success("deposit",100);
        var observed=false;
        observer.Callback=async (p,db,r,key,attempt,token)=>
        {
            if(key!=h.Prefix || p!=phase) return;
            var source=await db.Accounts.AsNoTracking().Where(x=>x.Id==h.AccountA.Id).Select(x=>x.Balance).SingleAsync(token);
            var target=await db.Accounts.AsNoTracking().Where(x=>x.Id==h.AccountB.Id).Select(x=>x.Balance).SingleAsync(token);
            Assert.Equal(80m,source); Assert.Equal(phase=="after_debit" ? 0m : 20m,target); observed=true;
            throw new IOException("Synthetic transport failure; test assembly only.");
        };
        using var response=await h.Send("transfer",20,h.Prefix);
        Assert.True(observed); Assert.Equal(HttpStatusCode.InternalServerError,response.StatusCode);
        Assert.Equal("internal_error",await FinanceHarness.Code(response));
        Assert.Equal(100m,await h.Balance(h.AccountA.Id)); Assert.Equal(0m,await h.Balance(h.AccountB.Id));
        Assert.Empty(await h.Records(h.Prefix)); observer.Callback=null;
        await h.Success("transfer",20,h.Prefix); Assert.Single(await h.Records(h.Prefix)); await h.Reconcile();
        var publicBody=await response.Content.ReadAsStringAsync();
        Assert.False(publicBody.Contains("Synthetic",StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("40P01",1,200)][InlineData("40001",1,200)][InlineData("55P03",1,200)]
    [InlineData("40P01",3,503)][InlineData("57014",3,503)][InlineData("23514",3,503)]
    public async Task OnlyAllowlistedServerAbortRetriesWithFreshContexts(string state,int failAttempts,int status)
    {
        var observer=new TestFinancialObserver(); using var h=await FinanceHarness.Create(observer); await h.Success("deposit",100);
        var contexts=new List<Guid>();
        observer.Callback=async (phase,db,r,key,attempt,token)=>
        {
            if(key!=h.Prefix || phase!="after_debit") return;
            contexts.Add(db.ContextId.InstanceId);
            if(attempt<=failAttempts)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('yui_test.sqlstate',{state},true)",token);
                await db.Database.ExecuteSqlRawAsync("DO $test$ BEGIN RAISE EXCEPTION USING ERRCODE = current_setting('yui_test.sqlstate'), MESSAGE = 'Synthetic server abort'; END $test$",token);
            }
        };
        using var response=await h.Send("transfer",20,h.Prefix);
        Assert.Equal(status,(int)response.StatusCode);
        var expected=FinancialRetry.IsRetryable(state) ? Math.Min(failAttempts+1,3) : 1;
        Assert.Equal(expected,contexts.Count); Assert.Equal(expected,contexts.Distinct().Count());
        Assert.Equal(status==200 ? 80m : 100m,await h.Balance(h.AccountA.Id));
        Assert.Equal(status==200 ? 20m : 0m,await h.Balance(h.AccountB.Id));
        Assert.Equal(status==200 ? 1 : 0,(await h.Records(h.Prefix)).Count); await h.Reconcile();
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task LostCommitAcknowledgmentUsesFreshAuthoritativeVerification(bool verificationUnavailable)
    {
        var observer=new TestFinancialObserver(); using var h=await FinanceHarness.Create(observer); await h.Success("deposit",100);
        var originalPid=0; var verifyPid=0; var reservations=0;
        observer.Callback=async (phase,db,r,key,attempt,token)=>
        {
            if(key!=h.Prefix) return;
            if(phase=="reserved") reservations++;
            if(phase=="committed")
            {
                originalPid=await db.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync(token);
                throw new IOException("Synthetic lost commit acknowledgement after actual PostgreSQL commit.");
            }
            if(phase=="verifying_commit")
            {
                verifyPid=await db.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync(token);
                if(verificationUnavailable) throw new IOException("Synthetic verification outage.");
            }
        };
        using var response=await h.Send("transfer",20,h.Prefix);
        Assert.Equal(verificationUnavailable ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK,response.StatusCode);
        if(verificationUnavailable) Assert.Equal("commit_outcome_uncertain",await FinanceHarness.Code(response));
        Assert.Equal(1,reservations); Assert.NotEqual(0,verifyPid); Assert.NotEqual(originalPid,verifyPid);
        Assert.Equal(80m,await h.Balance(h.AccountA.Id)); Assert.Equal(20m,await h.Balance(h.AccountB.Id));
        var record=Assert.Single(await h.Records(h.Prefix)); Assert.Equal(FinancialStatus.Success,record.Status);
        observer.Callback=null; Assert.Equal(record.Id,(await h.Success("transfer",20,h.Prefix)).Id); await h.Reconcile();
    }

    [Fact]
    public async Task MissingResultDuringUncertainCommitDoesNotTriggerAnotherAttempt()
    {
        var observer=new TestFinancialObserver(); using var h=await FinanceHarness.Create(observer); await h.Success("deposit",100);
        var attempts=0;
        observer.Callback=async (phase,db,r,key,attempt,token)=>
        {
            if(key!=h.Prefix) return;
            if(phase=="reserved") attempts++;
            // Close after real debit/credit/terminal writes, immediately before the commit call.
            // The engine must treat the failed commit call conservatively even though this test
            // can independently establish that closing this session rolled it back.
            if(phase=="before_commit") await db.Database.CloseConnectionAsync();
        };
        using var response=await h.Send("transfer",20,h.Prefix);
        Assert.Equal(HttpStatusCode.ServiceUnavailable,response.StatusCode); Assert.Equal("commit_outcome_uncertain",await FinanceHarness.Code(response));
        Assert.Equal(1,attempts); Assert.Empty(await h.Records(h.Prefix));
        Assert.Equal(100m,await h.Balance(h.AccountA.Id)); Assert.Equal(0m,await h.Balance(h.AccountB.Id));
        observer.Callback=null; await h.Success("transfer",20,h.Prefix); await h.Reconcile();
    }

    [Fact]
    public async Task RealPostgresDeadlockIsAbortedThenRetriedWithinThreeAttempts()
    {
        var observer=new TestFinancialObserver(); using var h=await FinanceHarness.Create(observer); await h.Success("deposit",100);
        await using var blocker=await TestDatabase.OpenVerifiedAsync(); await using var blockerTx=await blocker.BeginTransactionAsync();
        await using(var hold=new NpgsqlCommand("SELECT pg_advisory_xact_lock(6006006)",blocker,blockerTx)) await hold.ExecuteNonQueryAsync();
        var debit=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var attempts=new ConcurrentBag<int>();
        observer.Callback=async (phase,db,r,key,attempt,token)=>
        {
            if(key!=h.Prefix || phase!="after_debit") return;
            attempts.Add(attempt);
            if(attempt==1)
            {
                debit.SetResult();
                await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(6006006)",token);
            }
        };
        var operation=h.Send("transfer",20,h.Prefix); await debit.Task.WaitAsync(TimeSpan.FromSeconds(15));
        // Cycle: operation owns account row, waits advisory lock; blocker owns advisory,
        // waits account row. Either PostgreSQL-selected victim is valid and observed.
        PostgresException? serverError=null;
        try
        {
            await using var wait=new NpgsqlCommand("SELECT 1 FROM yui.\"Accounts\" WHERE \"Id\"=@id FOR UPDATE",blocker,blockerTx) {CommandTimeout=15};
            wait.Parameters.AddWithValue("id",h.AccountA.Id); await wait.ExecuteNonQueryAsync();
        }
        catch(PostgresException error) { serverError=error; Assert.Equal("40P01",error.SqlState); }
        await blockerTx.RollbackAsync(); using var response=await operation;
        Assert.Equal(HttpStatusCode.OK,response.StatusCode); Assert.InRange(attempts.Count,1,3);
        Assert.True(serverError is not null || attempts.Count>=2,"A real deadlock victim must be observed.");
        Assert.Single(await h.Records(h.Prefix)); await h.Reconcile();
    }
}
