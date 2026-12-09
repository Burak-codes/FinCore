using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using FinCore.Infrastructure.Database;
using FinCore.Infrastructure.Identity;

namespace FinCore.IntegrationTests;

[Collection("Reporting"),Trait("Category","Hardening")]
public sealed class HardeningTests
{
    [Fact]
    public async Task RemovedAdminAndCustomerRolesCannotAuthorizeStaleTokens()
    {
        using var h=await FinanceHarness.Create();
        Guid admin;
        using(var scope=h.Factory.Services.CreateScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<FinCoreDbContext>();
            admin=await db.Roles.Where(r=>r.Name=="Admin").Select(r=>r.Id).SingleAsync();
            db.UserRoles.Add(new(){UserId=h.UserA,RoleId=admin}); await db.SaveChangesAsync();
        }
        using var dual=h.Factory.CreateClient(); dual.DefaultRequestHeaders.Authorization=new("Bearer",HistoryApiTests.Token(h.UserA,["Customer","Admin"]));
        Assert.Equal(HttpStatusCode.OK,(await dual.GetAsync("/api/v1/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await h.A.GetAsync("/api/v1/customers/me")).StatusCode); // Old Customer-only claims no longer match.
        await using(var connection=await ReportingData.OpenMigrationVerified())
        {
            await using var command=new NpgsqlCommand("DELETE FROM yui.\"AspNetUserRoles\" WHERE \"UserId\"=@user AND \"RoleId\"=@role",connection);
            command.Parameters.AddWithValue("user",h.UserA);command.Parameters.AddWithValue("role",admin);
            Assert.Equal(1,await command.ExecuteNonQueryAsync());
        }
        Assert.Equal(HttpStatusCode.Forbidden,(await dual.GetAsync("/api/v1/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await h.A.GetAsync("/api/v1/customers/me")).StatusCode);
        await using(var connection=await ReportingData.OpenMigrationVerified())
        {
            await using var command=new NpgsqlCommand("DELETE FROM yui.\"AspNetUserRoles\" WHERE \"UserId\"=@user",connection);
            command.Parameters.AddWithValue("user",h.UserA);Assert.Equal(1,await command.ExecuteNonQueryAsync());
        }
        Assert.Equal(HttpStatusCode.Forbidden,(await h.A.GetAsync("/api/v1/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await h.Send("deposit",1,h.Prefix)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await h.B.GetAsync("/api/v1/accounts")).StatusCode);
        Assert.Empty(await h.Records(h.Prefix,true));
    }

    [Theory]
    [InlineData("unavailable")][InlineData("marker")][InlineData("schema")]
    public async Task ReadinessFailsSafelyAndRecoversWithoutInfrastructureChanges(string fault)
    {
        var state=new ReadinessState();
        using var factory=new FeatureFactory(extraServices:services=>
        {
            services.RemoveAll<DatabaseReadiness>();
            services.AddScoped<DatabaseReadiness>(p=>new FaultReadiness(p.GetRequiredService<LocalConfiguration>(),state));
        });
        using var client=factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK,(await client.GetAsync("/api/v1/health/ready")).StatusCode);
        state.Fault=fault;
        using var failed=await client.GetAsync("/api/v1/health/ready"); Assert.Equal(HttpStatusCode.ServiceUnavailable,failed.StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await client.GetAsync("/api/v1/health/live")).StatusCode);
        var body=await failed.Content.ReadAsStringAsync(); Assert.DoesNotContain("SELECT",body);Assert.DoesNotContain("Password",body);Assert.DoesNotContain("Synthetic",body);
        state.Fault=null;
        Assert.Equal(HttpStatusCode.OK,(await client.GetAsync("/api/v1/health/ready")).StatusCode);
    }
    private sealed class ReadinessState {internal string? Fault;}
    private sealed class FaultReadiness(LocalConfiguration config,ReadinessState state):DatabaseReadiness(config)
    {
        protected override string ExpectedEnvironment=>state.Fault=="marker" ? "dev" : base.ExpectedEnvironment;
        protected override string RequiredRelation=>state.Fault=="schema" ? "yui.missing_synthetic_dependency" : base.RequiredRelation;
        protected override Task Open(NpgsqlConnection connection,CancellationToken token)
            => state.Fault=="unavailable" ? Task.FromException(new IOException("Synthetic unavailable connection")) : base.Open(connection,token);
    }
}
