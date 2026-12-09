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

[Trait("Category", "Financial")]
public sealed class FinancialApiTests
{
    [Fact]
    public async Task DepositWithdrawalTransferHaveExactBalancesAndUniqueHistory()
    {
        using var h = await FinanceHarness.Create();
        var d = await h.Success("deposit", 100); var w = await h.Success("withdraw", 20); var t = await h.Success("transfer", 30);
        Assert.Equal(50m, await h.Balance(h.AccountA.Id)); Assert.Equal(30m, await h.Balance(h.AccountB.Id));
        Assert.Equal(3, new[] { d.TransactionNumber, w.TransactionNumber, t.TransactionNumber }.Distinct().Count());
        foreach (var result in new[] { d, w, t })
        {
            Assert.NotEqual(Guid.Empty, result.TransactionNumber); Assert.Equal("Success", result.Status);
            var record = Assert.Single(await h.Records((await RecordKey(h, result.Id))));
            Assert.Equal(result.Id, record.Id); Assert.Equal(FinancialStatus.Success, record.Status);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await h.A.GetAsync($"/api/v1/accounts/{h.AccountB.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await h.A.PatchAsJsonAsync($"/api/v1/accounts/{h.AccountA.Id}/balance", new { balance = 999 })).StatusCode);
        await h.Reconcile();
    }
    private static async Task<string> RecordKey(FinanceHarness h, Guid id)
    {
        using var scope = h.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FinCoreDbContext>().Transactions.Where(x => x.Id == id).Select(x => x.IdempotencyKey).SingleAsync();
    }

    [Theory]
    [InlineData("0", "invalid_amount")][InlineData("-1", "invalid_amount")]
    [InlineData("0.001", "excessive_precision")][InlineData("1.00000000000000000000000000001", "excessive_precision")]
    [InlineData("9999999999999999.991", "excessive_precision")][InlineData("10000000000000000", "amount_overflow")]
    [InlineData("1e100", "amount_overflow")][InlineData("1e-3", "excessive_precision")]
    [InlineData("\"1\"", "invalid_amount")][InlineData("null", "invalid_amount")]
    public async Task InvalidRawMoneyNeverCreatesHistory(string raw, string code)
    {
        using var h = await FinanceHarness.Create();
        using var response = await h.Raw("deposit", raw, h.Prefix);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); Assert.Equal(code, await FinanceHarness.Code(response));
        Assert.Empty(await h.Records(h.Prefix)); Assert.Equal(0m, await h.Balance(h.AccountA.Id));
        Assert.True(Guid.TryParse(response.Headers.GetValues("X-Correlation-ID").Single(), out _));
    }

    [Theory]
    [InlineData(null)][InlineData("")][InlineData("has space")][InlineData("' OR 1=1 --")]
    public async Task InvalidIdempotencyKeyNeverCreatesHistory(string? key)
    {
        using var h = await FinanceHarness.Create(); using var response = await h.Send("deposit", 1, key!);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); Assert.Equal("invalid_idempotency_key", await FinanceHarness.Code(response));
        Assert.Equal(0m, await h.Balance(h.AccountA.Id));
        using var longKey = await h.Raw("deposit", "1", new string('a',129)); Assert.Equal(HttpStatusCode.BadRequest, longKey.StatusCode);
    }

    [Fact]
    public async Task InvalidReferencesCurrencySelfTransferAndMassAssignmentLeaveNoHistory()
    {
        using var h = await FinanceHarness.Create();
        var cases = new[] {
            await h.Send("transfer",1,h.Prefix, target:h.AccountA.Id),
            await h.Send("deposit",1,h.Prefix, source:Guid.Empty),
            await h.Send("transfer",1,h.Prefix, target:Guid.NewGuid()),
            await h.Send("deposit",1,h.Prefix, source:h.AccountB.Id),
            await h.Raw("deposit","1",h.Prefix,currency:"USD") };
        Assert.Equal(new[] {400,400,404,404,400}, cases.Select(x => (int)x.StatusCode));
        var body = new { accountId=h.AccountA.Id, amount=1, currency="TRY", requesterId=h.UserB, balance=100 };
        using var request = new HttpRequestMessage(HttpMethod.Post,"/api/v1/transactions/deposit") { Content=JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key",h.Prefix);
        Assert.Equal(HttpStatusCode.BadRequest,(await h.A.SendAsync(request)).StatusCode);
        Assert.Empty(await h.Records(h.Prefix)); await h.Reconcile();
    }

    [Theory]
    [InlineData("deposit")][InlineData("withdraw")][InlineData("transfer")][InlineData("transfer-target")]
    public async Task InactiveAccountsPersistBusinessFailure(string operation)
    {
        using var h = await FinanceHarness.Create(); await h.Success("deposit",10);
        var id = operation=="transfer-target" ? h.AccountB.Id : h.AccountA.Id;
        Assert.Equal(HttpStatusCode.OK,(await h.Admin.PatchAsJsonAsync($"/api/v1/accounts/{id}/status",new {isActive=false})).StatusCode);
        using var response = await h.Send(operation=="transfer-target" ? "transfer" : operation,1,h.Prefix);
        Assert.Equal(HttpStatusCode.Conflict,response.StatusCode); Assert.Equal("account_inactive",await FinanceHarness.Code(response));
        Assert.Equal(FinancialStatus.Failed,Assert.Single(await h.Records(h.Prefix)).Status);
        Assert.Equal(HttpStatusCode.OK,(await h.Admin.PatchAsJsonAsync($"/api/v1/accounts/{id}/status",new {isActive=true})).StatusCode);
        using var replay=await h.Send(operation=="transfer-target" ? "transfer" : operation,1,h.Prefix);
        Assert.Equal("account_inactive",await FinanceHarness.Code(replay)); Assert.Single(await h.Records(h.Prefix));
        Assert.Equal(10m,await h.Balance(h.AccountA.Id)); await h.Reconcile();
    }

    [Theory]
    [InlineData("deposit")][InlineData("withdraw")][InlineData("transfer")]
    public async Task IdempotencyEquivalenceConflictNewKeysScopesAndResponseLoss(string operation)
    {
        using var h = await FinanceHarness.Create(); await h.Success("deposit",100);
        var first = await h.Success(operation,1,h.Prefix);
        using var replay = await h.Raw(operation,"1.00",h.Prefix);
        Assert.Equal(HttpStatusCode.OK,replay.StatusCode);
        Assert.Equal(first,await replay.Content.ReadFromJsonAsync<FinancialResult>());
        using var conflict = await h.Send(operation,2,h.Prefix);
        Assert.Equal(HttpStatusCode.Conflict,conflict.StatusCode); Assert.Equal("idempotency_conflict",await FinanceHarness.Code(conflict));
        var next = await h.Success(operation,1,h.Prefix+"-next"); Assert.NotEqual(first.Id,next.Id);
        await h.Success("deposit",100,client:h.B,source:h.AccountB.Id);
        var other = await h.Success(operation,1,h.Prefix,client:h.B,source:h.AccountB.Id,target:h.AccountA.Id);
        Assert.NotEqual(first.Id,other.Id); Assert.Equal(2,(await h.Records(h.Prefix)).Count);
        // Discarding the successful HTTP response is the response-loss/repeat case.
        var lostKey=h.Prefix+"-lost"; (await h.Send(operation,1,lostKey)).Dispose();
        var repeated=await h.Success(operation,1,lostKey); Assert.Equal(repeated.Id,Assert.Single(await h.Records(lostKey)).Id);
        await h.Reconcile();
    }

    [Theory]
    [InlineData("withdraw")][InlineData("transfer")]
    public async Task InsufficientFundsFailureReplaysAfterFunding(string operation)
    {
        using var h = await FinanceHarness.Create();
        using var first=await h.Send(operation,10,h.Prefix);
        Assert.Equal(HttpStatusCode.Conflict,first.StatusCode); Assert.Equal("insufficient_funds",await FinanceHarness.Code(first));
        var json=await first.Content.ReadFromJsonAsync<JsonElement>();
        await h.Success("deposit",100);
        using var replay=await h.Send(operation,10,h.Prefix);
        Assert.Equal("insufficient_funds",await FinanceHarness.Code(replay));
        Assert.Equal(json.GetProperty("transactionId").GetGuid(),(await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transactionId").GetGuid());
        Assert.Single(await h.Records(h.Prefix)); Assert.Equal(100m,await h.Balance(h.AccountA.Id)); await h.Reconcile();
    }

    [Fact]
    public async Task MaximumBalanceAndTransferTargetOverflowAreRejectedWithoutRounding()
    {
        using var h=await FinanceHarness.Create();
        await h.Success("deposit",Money.Maximum,client:h.B,source:h.AccountB.Id); await h.Success("deposit",1);
        foreach(var operation in new[]{"deposit","transfer"})
        {
            using var response=await h.Send(operation,0.01m,h.Prefix+operation,
                source:operation=="deposit" ? h.AccountB.Id : h.AccountA.Id,client:operation=="deposit" ? h.B : h.A);
            Assert.Equal(HttpStatusCode.Conflict,response.StatusCode); Assert.Equal("balance_overflow",await FinanceHarness.Code(response));
            Assert.Equal(FinancialStatus.Failed,Assert.Single(await h.Records(h.Prefix+operation)).Status);
        }
        Assert.Equal(Money.Maximum,await h.Balance(h.AccountB.Id)); Assert.Equal(1m,await h.Balance(h.AccountA.Id)); await h.Reconcile();
    }

    [Theory]
    [InlineData("missing",401)][InlineData("invalid",401)][InlineData("Admin",403)]
    [InlineData("Customer,Admin",403)][InlineData("Guest",403)][InlineData("none",403)]
    public async Task UnauthorizedPrincipalsCannotInitiateAnyFinancialOperation(string mode,int status)
    {
        using var h=await FinanceHarness.Create(); using var client=h.Factory.CreateClient();
        if(mode=="invalid") client.DefaultRequestHeaders.Authorization=new("Bearer","invalid-synthetic");
        else if(mode!="missing")
        {
            var claims=new List<Claim>{new("sub",h.UserA.ToString())};
            if(mode!="none") claims.AddRange(mode.Split(',').Select(r=>new Claim("role",r)));
            var jwt=new JwtSecurityToken(LocalConfiguration.Issuer,LocalConfiguration.Audience,claims,DateTime.UtcNow.AddMinutes(-1),DateTime.UtcNow.AddMinutes(5),
                new SigningCredentials(new SymmetricSecurityKey(Convert.FromHexString(FinanceHarness.Secret("test-jwt-key"))),SecurityAlgorithms.HmacSha256));
            client.DefaultRequestHeaders.Authorization=new("Bearer",new JwtSecurityTokenHandler().WriteToken(jwt));
        }
        foreach(var operation in new[]{"deposit","withdraw","transfer"})
        {
            using var response=await h.Send(operation,1,h.Prefix,client);
            Assert.Equal(status,(int)response.StatusCode);
        }
        Assert.Empty(await h.Records(h.Prefix)); Assert.Equal(0m,await h.Balance(h.AccountA.Id));
    }

    [Fact]
    public async Task CrossCustomerSourceAndReplayAfterActualRoleLossAreDenied()
    {
        using var h=await FinanceHarness.Create();
        foreach(var op in new[]{"deposit","withdraw","transfer"})
        {
            using var response=await h.Send(op,1,h.Prefix,source:h.AccountB.Id,target:h.AccountA.Id);
            Assert.Equal(HttpStatusCode.NotFound,response.StatusCode);
        }
        Assert.Empty(await h.Records(h.Prefix)); await h.Success("deposit",1,h.Prefix);
        // Runtime has no membership DELETE grant. A synthetic Admin membership is inserted
        // to prove a previously issued Customer token loses financial replay authorization.
        using var scope=h.Factory.Services.CreateScope(); var db=scope.ServiceProvider.GetRequiredService<FinCoreDbContext>();
        var adminRole=await db.Roles.Where(r=>r.Name=="Admin").Select(r=>r.Id).SingleAsync();
        db.UserRoles.Add(new(){UserId=h.UserA,RoleId=adminRole}); await db.SaveChangesAsync();
        using var replay=await h.Send("deposit",1,h.Prefix);
        Assert.Equal(HttpStatusCode.Forbidden,replay.StatusCode); Assert.Single(await h.Records(h.Prefix));
        Assert.Equal(1m,await h.Balance(h.AccountA.Id));
    }

    [Fact]
    public async Task RequesterRateLimitUsesApprovedDefaultsAndCannotEnableFaultInjection()
    {
        using var h=await FinanceHarness.Create(settings:new(5,15,60));
        for(var i=0;i<60;i++) { using var response=await h.Send("deposit",0,h.Prefix); Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode); }
        using var limited=await h.Send("deposit",1,h.Prefix);
        Assert.Equal(HttpStatusCode.TooManyRequests,limited.StatusCode); Assert.Equal("rate_limit_exceeded",await FinanceHarness.Code(limited));
        h.B.DefaultRequestHeaders.Add("X-Financial-Fault","after_credit");
        await h.Success("deposit",1,client:h.B,source:h.AccountB.Id); // Independent requester window; no HTTP fault switch.
        Assert.Empty(await h.Records(h.Prefix));
    }
}
