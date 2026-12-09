using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using FinCore.Application;
using FinCore.Domain;

namespace FinCore.IntegrationTests;

[Collection("Reporting"),Trait("Category","Reporting")]
public sealed class ReportingApiTests
{
    [Fact]
    public async Task KnownDatasetReportsExternalFlowsAccountDirectionsAndLogicalStatusCounts()
    {
        using var h=await FinanceHarness.Create(); var year=await ReportingData.EmptyYear(); var time=ReportingData.Utc(year,1,1);
        await ReportingData.Seed(h,FinancialType.Deposit,1000,time);
        await ReportingData.Seed(h,FinancialType.Transfer,300,time.AddHours(1));
        await ReportingData.Seed(h,FinancialType.Withdrawal,100,time.AddHours(2),other:true);
        var failed=await ReportingData.Seed(h,FinancialType.Transfer,2000,time.AddHours(3),failure:"insufficient_funds");
        var dates=ReportingData.Dates(year);
        var system=(await h.Admin.GetFromJsonAsync<SummaryReport>("/api/v1/reports/summary?"+dates))!;
        Assert.Equal(new ReportTotals(1000,100,300,3,1),system.Totals);
        var stats=(await h.Admin.GetFromJsonAsync<SummaryReport>("/api/v1/reports/transaction-statistics?"+dates))!; Assert.Equal(system,stats);
        var a=(await h.A.GetFromJsonAsync<SummaryReport>($"/api/v1/accounts/{h.AccountA.Id}/reports?{dates}"))!;
        var b=(await h.B.GetFromJsonAsync<SummaryReport>($"/api/v1/accounts/{h.AccountB.Id}/reports?{dates}"))!;
        Assert.Equal(new ReportTotals(1000,300,300,2,1),a.Totals); Assert.Equal(new ReportTotals(300,100,300,2,0),b.Totals);
        var adminTarget=(await h.Admin.GetFromJsonAsync<SummaryReport>($"/api/v1/accounts/{h.AccountB.Id}/reports?{dates}"))!;
        Assert.Equal(1,adminTarget.Totals.FailedCount);
        Assert.Equal(700m,await h.Balance(h.AccountA.Id)); Assert.Equal(200m,await h.Balance(h.AccountB.Id));
        Assert.Equal(900m,system.Totals.Inflow-system.Totals.Outflow);
        var detail=(await h.Admin.GetFromJsonAsync<HistoryItem>($"/api/v1/transactions/{failed}"))!; Assert.Equal("Failed",detail.Status);
        // Replay an actual engine key within another isolated account-day window and
        // verify reports count the stored logical transaction exactly once.
        var replayYear=await ReportingData.EmptyYear();
        var replayTime=ReportingData.Utc(replayYear,6,1); var id=await ReportingData.Seed(h,FinancialType.Deposit,1,replayTime);
        await using var connection=await TestDatabase.OpenVerifiedAsync();
        await using var command=new NpgsqlCommand("SELECT \"IdempotencyKey\" FROM yui.\"Transactions\" WHERE \"Id\"=@id",connection); command.Parameters.AddWithValue("id",id);
        var key=(string)(await command.ExecuteScalarAsync())!; await h.Success("deposit",1,key); await h.Success("deposit",1,key);
        var replayTotals=(await h.Admin.GetFromJsonAsync<SummaryReport>("/api/v1/reports/summary?"+ReportingData.Dates(replayYear,6,1)))!.Totals;
        Assert.Equal(new ReportTotals(1,0,0,1,0),replayTotals); await h.Reconcile();
    }

    [Fact]
    public async Task IstanbulMidnightLeapDayMonthYearAndMondayUseCompletedTimestamp()
    {
        using var h=await FinanceHarness.Create(); var year=await ReportingData.EmptyYear(leap:true);
        var midnight=ReportingData.Utc(year,3,1);
        await ReportingData.Seed(h,FinancialType.Deposit,0.01m,midnight.AddTicks(-10));
        var atBoundary=await ReportingData.Seed(h,FinancialType.Deposit,0.02m,midnight,created:midnight.AddDays(-5));
        await ReportingData.Seed(h,FinancialType.Deposit,0.04m,midnight.AddDays(1));
        var daily=(await h.Admin.GetFromJsonAsync<GroupedReport>("/api/v1/reports/daily?"+ReportingData.Dates(year,2,28,3)))!;
        Assert.Equal(new[]{new DateOnly(year,2,28),new DateOnly(year,2,29),new DateOnly(year,3,1)},daily.Items.Select(i=>i.PeriodStart));
        Assert.Equal(new[]{0m,0.01m,0.02m},daily.Items.Select(i=>i.Totals.Inflow));
        var monthly=(await h.Admin.GetFromJsonAsync<GroupedReport>("/api/v1/reports/monthly?"+ReportingData.Dates(year,2,28,3)))!;
        Assert.Equal(new[]{0.01m,0.02m},monthly.Items.Select(i=>i.Totals.Inflow));
        var firstMonday=new DateOnly(year,5,1); while(firstMonday.DayOfWeek!=DayOfWeek.Monday) firstMonday=firstMonday.AddDays(1);
        var monday=ReportingData.Utc(year,firstMonday.Month,firstMonday.Day);
        await ReportingData.Seed(h,FinancialType.Deposit,10,monday.AddTicks(-10)); await ReportingData.Seed(h,FinancialType.Deposit,20,monday);
        var weekly=(await h.Admin.GetFromJsonAsync<GroupedReport>($"/api/v1/reports/weekly?startDate={firstMonday.AddDays(-1):yyyy-MM-dd}&endDate={firstMonday.AddDays(1):yyyy-MM-dd}"))!;
        Assert.Equal(new[]{firstMonday.AddDays(-7),firstMonday},weekly.Items.Select(i=>i.PeriodStart));
        Assert.Equal(new[]{10m,20m},weekly.Items.Select(i=>i.Totals.Inflow));
        var newYear=ReportingData.Utc(year+1,1,1); await ReportingData.Seed(h,FinancialType.Deposit,30,newYear.AddTicks(-10)); await ReportingData.Seed(h,FinancialType.Deposit,40,newYear);
        var annual=(await h.Admin.GetFromJsonAsync<GroupedReport>($"/api/v1/reports/monthly?startDate={year}-12-31&endDate={year+1}-01-02"))!;
        Assert.Equal(new[]{new DateOnly(year,12,1),new DateOnly(year+1,1,1)},annual.Items.Select(i=>i.PeriodStart));
        Assert.Equal(new[]{30m,40m},annual.Items.Select(i=>i.Totals.Inflow));
        var history=(await h.A.GetFromJsonAsync<HistoryPage>($"/api/v1/accounts/{h.AccountA.Id}/transactions?start={Uri.EscapeDataString(midnight.ToString("O"))}&end={Uri.EscapeDataString(midnight.AddDays(1).ToString("O"))}"))!;
        Assert.Equal(atBoundary,Assert.Single(history.Items).Id); await h.Reconcile();
    }

    [Fact]
    public async Task DefaultThirtyDayWindowAndEmptyPeriodsAreBoundedAndZeroFilled()
    {
        var year=await ReportingData.EmptyYear(); var now=new DateTimeOffset(year,6,15,10,0,0,TimeSpan.Zero);
        using var h=await FinanceHarness.Create(clock:new FixedReportingClock(now));
        var report=(await h.Admin.GetFromJsonAsync<GroupedReport>("/api/v1/reports/daily"))!;
        Assert.Equal(new DateOnly(year,5,17),report.StartDate); Assert.Equal(new DateOnly(year,6,16),report.EndDate); Assert.Equal(30,report.Items.Count);
        Assert.All(report.Items,i=>Assert.Equal(new ReportTotals(0,0,0,0,0),i.Totals));
        var account=(await h.A.GetFromJsonAsync<SummaryReport>($"/api/v1/accounts/{h.AccountA.Id}/reports"))!;
        Assert.Equal(new ReportTotals(0,0,0,0,0),account.Totals);
        var emptyHistory=(await h.A.GetFromJsonAsync<HistoryPage>($"/api/v1/accounts/{h.AccountA.Id}/transactions"))!; Assert.Empty(emptyHistory.Items);
    }

    [Theory]
    [InlineData("startDate=2024-01-01")][InlineData("startDate=2024-02-30&endDate=2024-03-01")]
    [InlineData("startDate=2024-03-02&endDate=2024-03-01")][InlineData("startDate=2024-03-01&endDate=2024-03-01")]
    [InlineData("startDate=2024-01-01&endDate=2025-01-02")][InlineData("startDate=DROP%20TABLE&endDate=2024-03-01")]
    public async Task AllReportRoutesRejectInvalidOrExcessiveRanges(string query)
    {
        using var h=await FinanceHarness.Create();
        foreach(var route in new[]{"reports/summary","reports/daily","reports/weekly","reports/monthly","reports/transaction-statistics",$"accounts/{h.AccountA.Id}/reports"})
        {
            using var response=await h.Admin.GetAsync("/api/v1/"+route+"?"+query);
            Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode); Assert.Equal("invalid_report_range",await FinanceHarness.Code(response));
        }
    }

    [Fact]
    public async Task NumericAggregatesCanExceedAccountLimitAndUnrepresentableDecimalReturns422()
    {
        var observer=new TestReportingObserver(); using var h=await FinanceHarness.Create(reportingObserver:observer);
        var year=await ReportingData.EmptyYear(); var time=ReportingData.Utc(year,1,1);
        await ReportingData.Seed(h,FinancialType.Deposit,Money.Maximum,time);
        await ReportingData.Seed(h,FinancialType.Deposit,Money.Maximum,time,other:true);
        var route="/api/v1/reports/summary?"+ReportingData.Dates(year);
        var normal=(await h.Admin.GetFromJsonAsync<SummaryReport>(route))!; Assert.Equal(19999999999999999.98m,normal.Totals.Inflow);
        observer.Callback=async (phase,db,token)=>
        {
            if(phase!="summary_aggregate_read") return;
            // Actual PG SUM plus the production exact converter. Trillions of normal
            // numeric(18,2) records are not manufactured just to exceed decimal range.
            var raw=await db.Database.SqlQueryRaw<string>("SELECT sum(v)::text AS \"Value\" FROM (VALUES (79228162514264337593543950335::numeric),(0.01::numeric)) input(v)").SingleAsync(token);
            _=AggregateMoney.FromDatabase(raw);
        };
        using var overflow=await h.Admin.GetAsync(route);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,overflow.StatusCode); Assert.Equal("aggregate_overflow",await FinanceHarness.Code(overflow));
        var body=await overflow.Content.ReadAsStringAsync(); Assert.DoesNotContain("SELECT",body); Assert.DoesNotContain("Exception",body);
        observer.Callback=null; Assert.Equal(normal,(await h.Admin.GetFromJsonAsync<SummaryReport>(route))!); await h.Reconcile();
    }

    [Theory]
    [InlineData("startDate=&endDate=")][InlineData("startDate=2024-01-01&startDate=2024-02-01&endDate=2024-03-01")]
    [InlineData("customerId=00000000-0000-0000-0000-000000000000")]
    public async Task ReportQueryShapeRejectsEmptyDuplicateAndUnknownParameters(string query)
    {
        using var h=await FinanceHarness.Create(); using var response=await h.Admin.GetAsync("/api/v1/reports/summary?"+query);
        Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode); Assert.Equal("invalid_request",await FinanceHarness.Code(response));
    }
}
