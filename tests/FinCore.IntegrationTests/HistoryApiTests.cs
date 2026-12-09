using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using FinCore.Application;
using FinCore.Domain;
using FinCore.Infrastructure.Database;
using FinCore.Infrastructure.Identity;

namespace FinCore.IntegrationTests;

[Collection("Reporting"),Trait("Category","Reporting")]
public sealed class HistoryApiTests
{
    [Theory]
    [InlineData("deposit")][InlineData("withdraw")]
    public async Task FailedOwnOperationsRemainReadableOnlyToOwnerAndAdmin(string operation)
    {
        using var h=await FinanceHarness.Create();
        await h.Admin.PatchAsJsonAsync($"/api/v1/accounts/{h.AccountA.Id}/status",new{isActive=false});
        using var rejected=await h.Send(operation,1,h.Prefix); Assert.Equal(HttpStatusCode.Conflict,rejected.StatusCode);
        var id=(await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transactionId").GetGuid();
        var history=(await h.A.GetFromJsonAsync<HistoryPage>($"/api/v1/accounts/{h.AccountA.Id}/transactions"))!;
        Assert.Equal("Failed",Assert.Single(history.Items).Status);
        Assert.Equal(HttpStatusCode.OK,(await h.A.GetAsync($"/api/v1/transactions/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await h.Admin.GetAsync($"/api/v1/transactions/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await h.B.GetAsync($"/api/v1/transactions/{id}")).StatusCode);
        var totals=(await h.A.GetFromJsonAsync<SummaryReport>($"/api/v1/accounts/{h.AccountA.Id}/reports"))!.Totals;
        Assert.Equal(new ReportTotals(0,0,0,0,1),totals); await h.Reconcile();
    }
    [Fact]
    public async Task HistoryAndDetailScopeSuccessfulAndFailedTransfersWithoutCounterpartyDisclosure()
    {
        using var h=await FinanceHarness.Create();
        var deposit=await h.Success("deposit",1000); var transfer=await h.Success("transfer",300);
        var withdrawal=await h.Success("withdraw",100,client:h.B,source:h.AccountB.Id);
        using var failed=await h.Send("transfer",2000,h.Prefix); Assert.Equal(HttpStatusCode.Conflict,failed.StatusCode);
        var failedId=(await failed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transactionId").GetGuid();
        var a=(await h.A.GetFromJsonAsync<HistoryPage>($"/api/v1/accounts/{h.AccountA.Id}/transactions"))!;
        var b=(await h.B.GetFromJsonAsync<HistoryPage>($"/api/v1/accounts/{h.AccountB.Id}/transactions"))!;
        Assert.Equal(3,a.Total); Assert.Equal(2,b.Total);
        Assert.Contains(a.Items,t=>t.Id==deposit.Id); Assert.Contains(a.Items,t=>t.Id==failedId);
        Assert.DoesNotContain(b.Items,t=>t.Id==failedId); Assert.Contains(b.Items,t=>t.Id==withdrawal.Id);
        var outgoing=Assert.Single(a.Items,t=>t.Id==transfer.Id); var incoming=Assert.Single(b.Items,t=>t.Id==transfer.Id);
        Assert.Equal(h.AccountA.Id,outgoing.SourceAccountId); Assert.Null(outgoing.TargetAccountId);
        Assert.Null(incoming.SourceAccountId); Assert.Equal(h.AccountB.Id,incoming.TargetAccountId);
        foreach(var client in new[]{h.A,h.B}) Assert.Equal(HttpStatusCode.OK,(await client.GetAsync($"/api/v1/transactions/{transfer.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await h.A.GetAsync($"/api/v1/transactions/{failedId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await h.B.GetAsync($"/api/v1/transactions/{failedId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await h.B.GetAsync($"/api/v1/transactions/{deposit.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await h.A.GetAsync($"/api/v1/accounts/{h.AccountB.Id}/transactions")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await h.A.GetAsync($"/api/v1/accounts/{h.AccountB.Id}/reports")).StatusCode);
        var adminHistory=(await h.Admin.GetFromJsonAsync<HistoryPage>($"/api/v1/accounts/{h.AccountB.Id}/transactions"))!;
        Assert.Equal(3,adminHistory.Total); Assert.Contains(adminHistory.Items,t=>t.Id==failedId);
        var adminDetail=(await h.Admin.GetFromJsonAsync<HistoryItem>($"/api/v1/transactions/{transfer.Id}"))!;
        Assert.Equal(h.AccountA.Id,adminDetail.SourceAccountId); Assert.Equal(h.AccountB.Id,adminDetail.TargetAccountId);
        using var detail=await h.B.GetAsync($"/api/v1/transactions/{transfer.Id}"); var body=await detail.Content.ReadAsStringAsync();
        foreach(var forbidden in new[]{"requesterId","idempotencyKey","fingerprint","customerId","balance","sourceApplied","originTransactionId",h.AccountA.Id.ToString(),h.UserA.ToString()})
            Assert.False(body.Contains(forbidden,StringComparison.OrdinalIgnoreCase),"Sensitive participant metadata appeared in read DTO.");
        Assert.True(Guid.TryParse(detail.Headers.GetValues("X-Correlation-ID").Single(),out _));
        await h.Admin.PatchAsJsonAsync($"/api/v1/accounts/{h.AccountA.Id}/status",new{isActive=false});
        Assert.Equal(3,(await h.A.GetFromJsonAsync<HistoryPage>($"/api/v1/accounts/{h.AccountA.Id}/transactions"))!.Total);
        Assert.Equal(HttpStatusCode.OK,(await h.A.GetAsync($"/api/v1/accounts/{h.AccountA.Id}/reports")).StatusCode);
        await h.Reconcile();
    }

    [Fact]
    public async Task CombinedFiltersUseCompletedTimeInclusiveMoneyAndExclusiveEnd()
    {
        using var h=await FinanceHarness.Create(); var year=await ReportingData.EmptyYear(); var start=ReportingData.Utc(year,3,1);
        var before=await ReportingData.Seed(h,FinancialType.Deposit,100,start.AddTicks(-10));
        var atStart=await ReportingData.Seed(h,FinancialType.Deposit,10,start);
        var middle=await ReportingData.Seed(h,FinancialType.Deposit,20,start.AddHours(1));
        var upper=await ReportingData.Seed(h,FinancialType.Deposit,30,start.AddHours(2));
        var atEnd=await ReportingData.Seed(h,FinancialType.Deposit,20,start.AddDays(1));
        await ReportingData.Seed(h,FinancialType.Withdrawal,5,start.AddHours(3));
        var dates=$"start={Uri.EscapeDataString(start.ToString("O"))}&end={Uri.EscapeDataString(start.AddDays(1).ToString("O"))}";
        var url=$"/api/v1/accounts/{h.AccountA.Id}/transactions?{dates}&type=Deposit&minAmount=10&maxAmount=20&sort=amount&direction=asc";
        var result=(await h.A.GetFromJsonAsync<HistoryPage>(url))!;
        Assert.Equal(new[]{atStart,middle},result.Items.Select(t=>t.Id)); Assert.Equal(2,result.Total);
        Assert.DoesNotContain(result.Items,t=>t.Id==before || t.Id==upper || t.Id==atEnd);
        var empty=await h.A.GetFromJsonAsync<HistoryPage>(url.Replace("minAmount=10&maxAmount=20","minAmount=11&maxAmount=19"));
        Assert.Empty(empty!.Items); Assert.Equal(0,empty.Total);
        var minOnly=await h.A.GetFromJsonAsync<HistoryPage>($"/api/v1/accounts/{h.AccountA.Id}/transactions?{dates}&type=Deposit&minAmount=20");
        Assert.Equal(2,minOnly!.Total);
        var maxOnly=await h.A.GetFromJsonAsync<HistoryPage>($"/api/v1/accounts/{h.AccountA.Id}/transactions?{dates}&type=Deposit&maxAmount=10");
        Assert.Single(maxOnly!.Items);
        var submicro=await h.A.GetFromJsonAsync<HistoryPage>($"/api/v1/accounts/{h.AccountA.Id}/transactions?start={Uri.EscapeDataString(start.AddTicks(1).ToString("O"))}&end={Uri.EscapeDataString(start.AddTicks(9).ToString("O"))}");
        Assert.Empty(submicro!.Items);
        await ReportingData.Seed(h,FinancialType.Transfer,6,start.AddHours(4));
        var amounts=(await h.A.GetFromJsonAsync<HistoryPage>($"/api/v1/accounts/{h.AccountA.Id}/transactions?{dates}&sort=amount&direction=desc"))!;
        Assert.Equal(new[]{30m,20m,10m,6m,5m},amounts.Items.Select(t=>t.Amount));
        var types=(await h.A.GetFromJsonAsync<HistoryPage>($"/api/v1/accounts/{h.AccountA.Id}/transactions?{dates}&sort=type&direction=asc"))!;
        Assert.Equal(new[]{"Deposit","Deposit","Deposit","Transfer","Withdrawal"},types.Items.Select(t=>t.Type));
        await h.Reconcile();
    }

    [Fact]
    public async Task EqualTimestampPaginationHasNoMissingOrDuplicateRowsAndAllowlistedSorts()
    {
        using var h=await FinanceHarness.Create(); var year=await ReportingData.EmptyYear(); var completed=ReportingData.Utc(year,1,1);
        var ids=new List<Guid>(); for(var i=0;i<25;i++) ids.Add(await ReportingData.Seed(h,FinancialType.Deposit,1,completed));
        var route=$"/api/v1/accounts/{h.AccountA.Id}/transactions";
        var first=(await h.A.GetFromJsonAsync<HistoryPage>(route))!; var second=(await h.A.GetFromJsonAsync<HistoryPage>(route+"?page=2"))!;
        Assert.Equal(20,first.PageSize); Assert.Equal(20,first.Items.Count); Assert.Equal(5,second.Items.Count); Assert.Equal(25,first.Total);
        var expected=ids.OrderByDescending(x=>x.ToString("D"),StringComparer.Ordinal).ToArray();
        Assert.Equal(expected,first.Items.Concat(second.Items).Select(t=>t.Id));
        Assert.Equal(first.Items,(await h.A.GetFromJsonAsync<HistoryPage>(route))!.Items);
        var asc=(await h.A.GetFromJsonAsync<HistoryPage>(route+"?sort=completedAt&direction=asc&pageSize=100"))!;
        Assert.Equal(expected.Reverse(),asc.Items.Select(t=>t.Id));
        Assert.Equal(25,asc.Items.Select(t=>t.Id).Distinct().Count());
        foreach(var sort in new[]{"amount","type"})
        {
            var page=(await h.A.GetFromJsonAsync<HistoryPage>(route+"?sort="+sort+"&direction=desc&pageSize=100"))!;
            Assert.Equal(expected,page.Items.Select(t=>t.Id));
        }
        var empty=(await h.A.GetFromJsonAsync<HistoryPage>(route+"?page=3"))!; Assert.Empty(empty.Items); Assert.Equal(25,empty.Total);
        Assert.Equal(HttpStatusCode.OK,(await h.Admin.GetAsync(route)).StatusCode); await h.Reconcile();
    }

    [Theory]
    [InlineData("start=not-a-date")][InlineData("start=2024-01-01")]
    [InlineData("start=2024-01-02T00%3A00%3A00Z&end=2024-01-01T00%3A00%3A00Z")]
    [InlineData("type=Pending")][InlineData("type=9")][InlineData("minAmount=-1")]
    [InlineData("minAmount=0.001")][InlineData("maxAmount=10000000000000000")]
    [InlineData("minAmount=2&maxAmount=1")][InlineData("page=0")][InlineData("pageSize=101")]
    [InlineData("page=2147483647&pageSize=100")][InlineData("page=999999999999999999")]
    [InlineData("sort=amount%3BDROP%20TABLE%20Transactions")][InlineData("direction=desc%20--")]
    [InlineData("start=")][InlineData("page=1&page=2")][InlineData("requesterId=00000000-0000-0000-0000-000000000000")]
    public async Task InvalidHistoryInputsHaveStableSanitizedProblems(string query)
    {
        using var h=await FinanceHarness.Create(); using var response=await h.A.GetAsync($"/api/v1/accounts/{h.AccountA.Id}/transactions?{query}");
        Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode); Assert.Equal("application/problem+json",response.Content.Headers.ContentType!.MediaType);
        var json=await response.Content.ReadFromJsonAsync<JsonElement>(); Assert.True(json.TryGetProperty("code",out _));
        Assert.Equal(0m,await h.Balance(h.AccountA.Id)); Assert.Empty(await h.Records(h.Prefix,true));
    }

    [Theory]
    [InlineData("missing",401)][InlineData("invalid",401)][InlineData("none",403)][InlineData("Guest",403)]
    public async Task ReadRoutesRequireValidJwtAndCustomerOrAdminRole(string role,int status)
    {
        using var h=await FinanceHarness.Create(); using var client=h.Factory.CreateClient();
        if(role=="invalid") client.DefaultRequestHeaders.Authorization=new("Bearer","invalid-synthetic");
        else if(role!="missing") client.DefaultRequestHeaders.Authorization=new("Bearer",Token(h.UserA,role=="none" ? [] : [role]));
        foreach(var route in new[]{$"accounts/{h.AccountA.Id}/transactions","transactions/"+Guid.NewGuid(),$"accounts/{h.AccountA.Id}/reports","reports/summary","reports/daily","reports/weekly","reports/monthly","reports/transaction-statistics","reports/reconciliation"})
            Assert.Equal(status,(int)(await client.GetAsync("/api/v1/"+route)).StatusCode);
    }

    [Fact]
    public async Task CustomerCannotReadSystemReportsAndActualDualRoleCanReadAsAdminButCannotInitiateMoney()
    {
        using var h=await FinanceHarness.Create();
        foreach(var route in new[]{"summary","daily","weekly","monthly","transaction-statistics","reconciliation"})
            Assert.Equal(HttpStatusCode.Forbidden,(await h.A.GetAsync("/api/v1/reports/"+route)).StatusCode);
        using var scope=h.Factory.Services.CreateScope(); var db=scope.ServiceProvider.GetRequiredService<FinCoreDbContext>();
        var adminRole=await db.Roles.Where(r=>r.Name=="Admin").Select(r=>r.Id).SingleAsync();
        Assert.False(await db.UserRoles.AnyAsync(r=>r.UserId==h.UserA && r.RoleId==adminRole));
        foreach(var roles in new[]{new[]{"Admin"},new[]{"Customer","Admin"}})
        {
            using var stale=h.Factory.CreateClient(); stale.DefaultRequestHeaders.Authorization=new("Bearer",Token(h.UserA,roles));
            Assert.Equal(HttpStatusCode.Forbidden,(await stale.GetAsync("/api/v1/reports/summary")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden,(await stale.GetAsync($"/api/v1/accounts/{h.AccountB.Id}/transactions")).StatusCode);
        }
        db.UserRoles.Add(new(){UserId=h.UserA,RoleId=adminRole}); await db.SaveChangesAsync();
        using var dual=h.Factory.CreateClient(); dual.DefaultRequestHeaders.Authorization=new("Bearer",Token(h.UserA,["Customer","Admin"]));
        Assert.Equal(HttpStatusCode.OK,(await dual.GetAsync("/api/v1/reports/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await dual.GetAsync($"/api/v1/accounts/{h.AccountB.Id}/transactions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await h.Send("deposit",1,h.Prefix,dual)).StatusCode);
        Assert.Empty(await h.Records(h.Prefix,true));
    }

    internal static string Token(Guid user,string[] roles)
    {
        var claims=new[]{new Claim("sub",user.ToString())}.Concat(roles.Select(r=>new Claim("role",r)));
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(LocalConfiguration.Issuer,LocalConfiguration.Audience,claims,
            DateTime.UtcNow.AddMinutes(-1),DateTime.UtcNow.AddMinutes(5),new SigningCredentials(new SymmetricSecurityKey(Convert.FromHexString(FinanceHarness.Secret("test-jwt-key"))),SecurityAlgorithms.HmacSha256)));
    }
}
