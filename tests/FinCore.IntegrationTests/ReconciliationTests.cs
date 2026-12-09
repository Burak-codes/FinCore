using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using FinCore.Application;

namespace FinCore.IntegrationTests;

[Collection("Reporting"),Trait("Category","Reporting")]
public sealed class ReconciliationTests
{
    [Fact]
    public async Task AdminReconciliationReportsCorrectAccountsAndWholeSystemWithoutMutation()
    {
        using var h=await FinanceHarness.Create(); await h.Success("deposit",1000,h.Prefix); await h.Success("deposit",1000,h.Prefix);
        await h.Success("transfer",300); await h.Success("withdraw",100,client:h.B,source:h.AccountB.Id);
        using var failed=await h.Send("withdraw",2000,h.Prefix+"-failed"); Assert.Equal(HttpStatusCode.Conflict,failed.StatusCode);
        var one=(await h.Admin.GetFromJsonAsync<ReconciliationReport>($"/api/v1/reports/reconciliation?accountId={h.AccountA.Id}"))!;
        Assert.True(one.Matches); Assert.Equal(0,one.MismatchedAccounts); Assert.Equal(1,one.TotalAccounts);
        Assert.Equal(700m,one.TotalActualBalance); Assert.Equal(700m,one.TotalExpectedBalance); Assert.Equal(0m,one.Difference);
        var row=Assert.Single(one.Items); Assert.Equal(h.AccountA.Id,row.AccountId); Assert.True(row.Matches);
        var system=(await h.Admin.GetFromJsonAsync<ReconciliationReport>("/api/v1/reports/reconciliation?pageSize=100"))!;
        Assert.True(system.Matches); Assert.Equal(0,system.MismatchedAccounts); Assert.Equal(system.TotalActualBalance,system.TotalExpectedBalance);
        Assert.True(system.TotalAccounts>=2); Assert.InRange(system.Items.Count,1,100);
        Assert.Equal(700m,await h.Balance(h.AccountA.Id)); Assert.Equal(200m,await h.Balance(h.AccountB.Id));
        Assert.Equal(HttpStatusCode.Forbidden,(await h.A.GetAsync("/api/v1/reports/reconciliation")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await h.Admin.GetAsync("/api/v1/reports/reconciliation?accountId="+Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await h.Admin.GetAsync("/api/v1/reports/reconciliation?pageSize=101")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await h.Admin.GetAsync("/api/v1/reports/reconciliation?page=2147483647&pageSize=100")).StatusCode);
        await h.Reconcile();
    }

    [Fact]
    public async Task DeliberateStoredDiscrepancyIsDetectedWithoutCorrectionAndRollbackRestoresOnlyTestMutation()
    {
        using var h=await FinanceHarness.Create(); await h.Success("deposit",100);
        var report=await ReportingData.Discrepancy(h);
        Assert.False(report.Matches); Assert.Equal(1,report.MismatchedAccounts); Assert.Equal(107m,report.TotalActualBalance);
        Assert.Equal(100m,report.TotalExpectedBalance); Assert.Equal(7m,report.Difference);
        var account=Assert.Single(report.Items); Assert.False(account.Matches); Assert.Equal(7m,account.Difference);
        Assert.Equal(100m,await h.Balance(h.AccountA.Id)); await h.Reconcile();
        await using var connection=await TestDatabase.OpenVerifiedAsync();
        await using var privilege=new NpgsqlCommand("SELECT NOT has_column_privilege(current_user,'yui.\"Accounts\"','Balance','UPDATE') AND NOT has_table_privilege(current_user,'yui.\"Transactions\"','DELETE') AND NOT has_schema_privilege(current_user,'yui','CREATE')",connection);
        Assert.Equal(true,await privilege.ExecuteScalarAsync());
    }

    [Fact]
    public async Task ConcurrentTransferCommitsWhileReadOnlyRepeatableReadPreservesOneSnapshot()
    {
        var observer=new TestReportingObserver(); using var h=await FinanceHarness.Create(reportingObserver:observer); await h.Success("deposit",1000);
        var totalsRead=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        observer.Callback=async (phase,db,token)=>
        {
            if(phase!="reconciliation_totals_read") return;
            var mode=await db.Database.SqlQueryRaw<string>("SELECT current_setting('transaction_isolation') || '/' || current_setting('transaction_read_only') AS \"Value\"").SingleAsync(token);
            Assert.Equal("repeatable read/on",mode); totalsRead.TrySetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(20),token);
        };
        var read=h.Admin.GetAsync($"/api/v1/reports/reconciliation?accountId={h.AccountA.Id}");
        await totalsRead.Task.WaitAsync(TimeSpan.FromSeconds(15));
        try { await h.Success("transfer",100).WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { release.TrySetResult(); }
        using var response=await read; Assert.Equal(HttpStatusCode.OK,response.StatusCode);
        var report=(await response.Content.ReadFromJsonAsync<ReconciliationReport>())!;
        Assert.True(report.Matches); Assert.Equal(1000m,report.TotalActualBalance); Assert.Equal(1000m,Assert.Single(report.Items).ActualBalance);
        Assert.Equal(900m,await h.Balance(h.AccountA.Id)); Assert.Equal(100m,await h.Balance(h.AccountB.Id));
        observer.Callback=null;
        var next=(await h.Admin.GetFromJsonAsync<ReconciliationReport>($"/api/v1/reports/reconciliation?accountId={h.AccountA.Id}"))!;
        Assert.True(next.Matches); Assert.Equal(900m,next.TotalActualBalance); await h.Reconcile();
    }
}
