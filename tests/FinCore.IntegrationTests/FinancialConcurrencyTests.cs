using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit.Abstractions;
using FinCore.Application;
using FinCore.Domain;
using FinCore.Infrastructure.Database;

namespace FinCore.IntegrationTests;

[Trait("Category", "FinancialConcurrency")]
public sealed class FinancialConcurrencyTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("A","deposit",10,100,0,2000,0)]
    [InlineData("B","withdraw",20,50,50,0,0)]
    [InlineData("C","transfer",20,50,50,0,1000)]
    [InlineData("D","withdraw",100,100,0,900,0)]
    public async Task HundredRequestsHaveGenuineDatabaseOverlapAndReconcile(string scenario,string operation,int amount,int successes,int failures,int sourceFinal,int targetFinal)
    {
        var gate=new DatabaseGate(12); using var h=await FinanceHarness.Create(gate);
        await h.Success("deposit",1000);
        var prefix=h.Prefix+"-race-"; gate.Prefix=prefix;
        await using var blocker=await TestDatabase.OpenVerifiedAsync(); await using var blockTx=await blocker.BeginTransactionAsync();
        await Lock(blocker,blockTx,h.AccountA.Id);
        var start=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopwatch=Stopwatch.StartNew();
        var tasks=Enumerable.Range(0,100).Select(async i=>
        {
            await start.Task;
            return await h.Send(operation,amount,prefix+(scenario=="D" ? "same" : i));
        }).ToArray();
        start.SetResult();
        int waiting;
        try
        {
            await gate.Ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(gate.Pids.Count>=12); // Different real backend sessions, each with an open DB transaction.
            gate.Release.TrySetResult();
            waiting=await ObserveWaiters(blocker,blockTx,gate.Pids.Keys.ToArray());
            Assert.True(waiting>=2,"At least two real PostgreSQL lock waiters must be observed.");
        }
        finally { gate.Release.TrySetResult(); await blockTx.RollbackAsync(); }
        var responses=await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromMinutes(2)); stopwatch.Stop();
        Assert.Equal(successes,responses.Count(r=>r.StatusCode==HttpStatusCode.OK));
        Assert.Equal(failures,responses.Count(r=>r.StatusCode==HttpStatusCode.Conflict));
        Assert.All(responses,r=>Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict));
        foreach(var failed in responses.Where(r=>r.StatusCode==HttpStatusCode.Conflict)) Assert.Equal("insufficient_funds",await FinanceHarness.Code(failed));
        Assert.Equal((decimal)sourceFinal,await h.Balance(h.AccountA.Id)); Assert.Equal((decimal)targetFinal,await h.Balance(h.AccountB.Id));
        var records=await h.Records(prefix,true);
        Assert.Equal(scenario=="D" ? 1 : 100,records.Count);
        Assert.Equal(scenario=="D" ? 1 : successes,records.Count(r=>r.Status==FinancialStatus.Success));
        Assert.Equal(failures,records.Count(r=>r.Status==FinancialStatus.Failed));
        Assert.DoesNotContain(records,r=>r.Status==FinancialStatus.Pending);
        if(scenario=="D")
        {
            var replayed=await Task.WhenAll(responses.Select(r=>r.Content.ReadFromJsonAsync<FinancialResult>()));
            Assert.All(replayed,r=>Assert.Equal(replayed[0],r));
        }
        await h.Reconcile();
        output.WriteLine($"Scenario {scenario}: HTTP in-flight=100; pool max=32; distinct barrier backends={gate.Pids.Count}; observed lock waiters={waiting}; HTTP success={successes}, business insufficient={failures}; terminal records={records.Count}; balances={sourceFinal}/{targetFinal}; reconciliation=PASS; elapsed_ms={stopwatch.ElapsedMilliseconds}. Overrides lock=30s command=60s rate=1000/min queue=0.");
        foreach(var response in responses) response.Dispose();
    }

    [Fact]
    public async Task OppositeDirectionTransfersUseTheSamePostgresUuidLockOrder()
    {
        var gate=new DatabaseGate(12); using var h=await FinanceHarness.Create(gate);
        await h.Success("deposit",1000); await h.Success("deposit",1000,client:h.B,source:h.AccountB.Id);
        var prefix=h.Prefix+"-opposite-"; gate.Prefix=prefix;
        var tasks=Enumerable.Range(0,100).Select(i=>i%2==0
            ? h.Send("transfer",10,prefix+i)
            : h.Send("transfer",10,prefix+i,h.B,h.AccountB.Id,h.AccountA.Id)).ToArray();
        try { await gate.Ready.Task.WaitAsync(TimeSpan.FromSeconds(30)); Assert.True(gate.Pids.Count>=12); }
        finally { gate.Release.TrySetResult(); }
        var responses=await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromMinutes(2));
        Assert.All(responses,r=>Assert.Equal(HttpStatusCode.OK,r.StatusCode));
        Assert.Equal(1000m,await h.Balance(h.AccountA.Id)); Assert.Equal(1000m,await h.Balance(h.AccountB.Id));
        Assert.Equal(100,(await h.Records(prefix,true)).Count); await h.Reconcile();
        output.WriteLine($"Opposite transfers: 100 Success, balances=1000/1000, barrier backends={gate.Pids.Count}, reconciliation=PASS.");
    }

    [Theory]
    [InlineData("deposit")][InlineData("withdraw")][InlineData("transfer")]
    public async Task ConcurrentSameKeyDifferentPayloadHasOneWinner(string operation)
    {
        var gate=new DatabaseGate(12); using var h=await FinanceHarness.Create(gate); await h.Success("deposit",1000);
        var key=h.Prefix+"-conflict"; gate.Prefix=key;
        var tasks=Enumerable.Range(0,100).Select(i=>h.Send(operation,i%2==0 ? 10 : 20,key)).ToArray();
        try { await gate.Ready.Task.WaitAsync(TimeSpan.FromSeconds(30)); }
        finally { gate.Release.TrySetResult(); }
        var responses=await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromMinutes(2));
        Assert.Equal(50,responses.Count(r=>r.StatusCode==HttpStatusCode.OK)); Assert.Equal(50,responses.Count(r=>r.StatusCode==HttpStatusCode.Conflict));
        foreach(var failed in responses.Where(r=>r.StatusCode==HttpStatusCode.Conflict)) Assert.Equal("idempotency_conflict",await FinanceHarness.Code(failed));
        var record=Assert.Single(await h.Records(key)); Assert.Contains(record.Amount,new[]{10m,20m});
        Assert.Equal(operation=="deposit" ? 1000m+record.Amount : 1000m-record.Amount,await h.Balance(h.AccountA.Id));
        Assert.Equal(operation=="transfer" ? record.Amount : 0m,await h.Balance(h.AccountB.Id)); await h.Reconcile();
        output.WriteLine($"Conflicting {operation}: 50 replay successes, 50 fingerprint conflicts, 1 terminal record, barrier backends={gate.Pids.Count}.");
    }

    [Theory]
    [InlineData("deposit")][InlineData("transfer")]
    public async Task ConcurrentEquivalentDepositAndTransferHaveOnlyOneEffect(string operation)
    {
        var gate=new DatabaseGate(12); using var h=await FinanceHarness.Create(gate); await h.Success("deposit",1000);
        var key=h.Prefix+"-duplicate"; gate.Prefix=key;
        var tasks=Enumerable.Range(0,100).Select(_=>h.Send(operation,10,key)).ToArray();
        try { await gate.Ready.Task.WaitAsync(TimeSpan.FromSeconds(30)); }
        finally { gate.Release.TrySetResult(); }
        var responses=await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromMinutes(2));
        Assert.All(responses,r=>Assert.Equal(HttpStatusCode.OK,r.StatusCode));
        var results=await Task.WhenAll(responses.Select(r=>r.Content.ReadFromJsonAsync<FinancialResult>())); Assert.All(results,r=>Assert.Equal(results[0],r));
        Assert.Single(await h.Records(key)); Assert.Equal(operation=="deposit" ? 1010m : 990m,await h.Balance(h.AccountA.Id)); await h.Reconcile();
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task AdminDeactivationAndFinanceSerializeInBothOrders(bool financeFirst)
    {
        var observer=new TestFinancialObserver(); using var h=await FinanceHarness.Create(observer); await h.Success("deposit",100);
        if(financeFirst)
        {
            var locked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            observer.Callback=async (phase,db,r,key,attempt,token)=> { if(phase=="locked" && key==h.Prefix) { locked.SetResult(); await release.Task; } };
            var financial=h.Send("withdraw",20,h.Prefix); await locked.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var deactivate=h.Admin.PatchAsJsonAsync($"/api/v1/accounts/{h.AccountA.Id}/status",new{isActive=false});
            await using var monitor=await TestDatabase.OpenVerifiedAsync();
            try { Assert.True(await ObserveWaiters(monitor,null)>=1); }
            finally { release.TrySetResult(); }
            Assert.Equal(HttpStatusCode.OK,(await financial).StatusCode); Assert.Equal(HttpStatusCode.OK,(await deactivate).StatusCode);
            Assert.Equal(80m,await h.Balance(h.AccountA.Id));
        }
        else
        {
            await using var connection=await TestDatabase.OpenVerifiedAsync(); await using var tx=await connection.BeginTransactionAsync();
            await Lock(connection,tx,h.AccountA.Id);
            await using(var update=new NpgsqlCommand("UPDATE yui.\"Accounts\" SET \"IsActive\"=false WHERE \"Id\"=@id",connection,tx)) { update.Parameters.AddWithValue("id",h.AccountA.Id); await update.ExecuteNonQueryAsync(); }
            var financial=h.Send("withdraw",20,h.Prefix);
            try { Assert.True(await ObserveWaiters(connection,tx)>=1); }
            finally { await tx.CommitAsync(); }
            using var response=await financial; Assert.Equal(HttpStatusCode.Conflict,response.StatusCode); Assert.Equal("account_inactive",await FinanceHarness.Code(response));
            Assert.Equal(100m,await h.Balance(h.AccountA.Id));
        }
        Assert.Single(await h.Records(h.Prefix)); await h.Reconcile();
    }

    private static async Task Lock(NpgsqlConnection connection,NpgsqlTransaction tx,Guid id)
    {
        await using var command=new NpgsqlCommand("SELECT 1 FROM yui.\"Accounts\" WHERE \"Id\"=@id FOR UPDATE",connection,tx);
        command.Parameters.AddWithValue("id",id); await command.ExecuteNonQueryAsync();
    }
    private static async Task<int> ObserveWaiters(NpgsqlConnection connection,NpgsqlTransaction? tx,int[]? pids=null)
    {
        var max=0;
        for(var i=0;i<100;i++)
        {
            await using var clear=new NpgsqlCommand("SELECT pg_stat_clear_snapshot()",connection,tx); await clear.ExecuteNonQueryAsync();
            await using var command=new NpgsqlCommand("SELECT count(*)::int FROM pg_stat_activity WHERE usename='yui_test_runtime' AND wait_event_type='Lock' AND (@all OR pid=ANY(@pids))",connection,tx);
            command.Parameters.AddWithValue("all",pids is null); command.Parameters.AddWithValue("pids",pids??Array.Empty<int>());
            max=Math.Max(max,(int)(await command.ExecuteScalarAsync())!); if(max>=2) return max;
            await Task.Delay(50);
        }
        return max;
    }

    private sealed class DatabaseGate(int minimum):FinancialObserver
    {
        internal string? Prefix {get;set;}
        internal readonly ConcurrentDictionary<int,bool> Pids=new();
        internal readonly TaskCompletionSource Ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async Task Observe(string phase,FinCoreDbContext db,FinancialRequest request,string key,int attempt,CancellationToken token)
        {
            if(phase!="before_reservation" || Prefix is null || !key.StartsWith(Prefix,StringComparison.Ordinal)) return;
            var pid=await db.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync(token);
            Pids.TryAdd(pid,true); if(Pids.Count>=minimum) Ready.TrySetResult();
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(35),token);
        }
    }
}
