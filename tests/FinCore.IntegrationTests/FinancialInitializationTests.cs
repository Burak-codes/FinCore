using System.Data.Common;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using FinCore.Infrastructure.Database;

namespace FinCore.IntegrationTests;

[Collection("Reporting"),Trait("Category","Hardening")]
public sealed class FinancialInitializationTests
{
    [Theory]
    [InlineData("wrong_value")][InlineData("missing_row")]
    public async Task MarkerMismatchBeforeReservationFailsClosedWithControlled503(string faultMode)
    {
        var fault=new MarkerFault(faultMode);
        using var factory=new FeatureFactory(extraServices:s=>s.AddDbContext<FinCoreDbContext>(o=>o.AddInterceptors(fault)));
        using var h=await FinanceHarness.Create(); // independent authenticated synthetic user/account
        using var client=factory.CreateClient();client.DefaultRequestHeaders.Authorization=h.A.DefaultRequestHeaders.Authorization;
        _=factory.Services;fault.Armed=true;
        using var response=await h.Send("deposit",1,h.Prefix,client);
        Assert.Equal(HttpStatusCode.ServiceUnavailable,response.StatusCode);Assert.Equal("database_environment_mismatch",await FinanceHarness.Code(response));
        Assert.True(fault.Observed);Assert.Empty(await h.Records(h.Prefix));Assert.Equal(0m,await h.Balance(h.AccountA.Id));
    }

    [Fact]
    public async Task ConnectionFailureBeforeReservationDoesNotCreateBusinessFailure()
    {
        var fault=new ConnectionFault();
        using var factory=new FeatureFactory(extraServices:s=>s.AddDbContext<FinCoreDbContext>(o=>o.AddInterceptors(fault)));
        using var h=await FinanceHarness.Create();using var client=factory.CreateClient();client.DefaultRequestHeaders.Authorization=h.A.DefaultRequestHeaders.Authorization;
        _=factory.Services;fault.Armed=true;
        using var response=await h.Send("deposit",1,h.Prefix,client);
        Assert.Equal(HttpStatusCode.ServiceUnavailable,response.StatusCode);Assert.Equal("financial_temporarily_unavailable",await FinanceHarness.Code(response));
        Assert.Equal(2,fault.Opens);Assert.Empty(await h.Records(h.Prefix));Assert.Equal(0m,await h.Balance(h.AccountA.Id));
    }

    [Fact]
    public async Task ActualStatementTimeoutAfterDebitRollsBackWithoutRetryOrFailedRecord()
    {
        var observer=new TestFinancialObserver();using var h=await FinanceHarness.Create(observer);await h.Success("deposit",100);
        var attempts=0;
        observer.Callback=async(phase,db,request,key,attempt,token)=>
        {
            if(key!=h.Prefix || phase!="after_debit")return;attempts++;
            await db.Database.ExecuteSqlRawAsync("SET LOCAL statement_timeout='250ms'",token);
            await db.Database.ExecuteSqlRawAsync("SELECT pg_sleep(2)",token);
        };
        using var response=await h.Send("transfer",10,h.Prefix);
        Assert.Equal(HttpStatusCode.ServiceUnavailable,response.StatusCode);Assert.Equal(1,attempts);
        Assert.Empty(await h.Records(h.Prefix));Assert.Equal(100m,await h.Balance(h.AccountA.Id));Assert.Equal(0m,await h.Balance(h.AccountB.Id));await h.Reconcile();
    }
    private sealed class MarkerFault(string mode):DbCommandInterceptor
    {
        internal bool Armed;internal bool Observed;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,CommandEventData data,InterceptionResult<DbDataReader> result,CancellationToken token=default)
        {
            if(Armed && command.CommandText.Contains("yui_environment.identity",StringComparison.Ordinal))
            {
                if(mode=="missing_row")
                {
                    var prior=command.CommandText;
                    command.CommandText=prior.Replace("database_name = current_database()","database_name = current_database() AND FALSE",StringComparison.Ordinal);
                    Observed=command.CommandText!=prior;
                }
                else foreach(DbParameter p in command.Parameters)if(p.Value is string text && text.EndsWith("-foundation-v1",StringComparison.Ordinal)){p.Value="synthetic-wrong-marker";Observed=true;}
            }
            return ValueTask.FromResult(result);
        }
    }
    private sealed class ConnectionFault:DbConnectionInterceptor
    {
        internal bool Armed;internal int Opens;
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,ConnectionEventData data,InterceptionResult result,CancellationToken token=default)
        {
            if(Armed && ++Opens==2)throw new Npgsql.NpgsqlException("Synthetic connection unavailable before financial transaction.");
            return ValueTask.FromResult(result);
        }
    }
}
