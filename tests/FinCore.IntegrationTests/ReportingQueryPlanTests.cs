using System.Text.RegularExpressions;
using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Xunit.Abstractions;
using FinCore.Application;
using FinCore.Domain;

namespace FinCore.IntegrationTests;

[Collection("Reporting"),Trait("Category","Reporting")]
public sealed class ReportingQueryPlanTests(ITestOutputHelper output)
{
    [Fact]
    public async Task RepresentativePlansAreMeasuredOnMarkedPostgresWithRealSyntheticData()
    {
        using var h=await FinanceHarness.Create(); var year=await ReportingData.EmptyYear(); var start=ReportingData.Utc(year,1,1);
        for(var i=0;i<200;i++) await ReportingData.Seed(h,FinancialType.Deposit,1,start.AddMinutes(i));
        var route=$"/api/v1/accounts/{h.AccountA.Id}/transactions";
        var defaultPage=(await h.A.GetFromJsonAsync<HistoryPage>(route))!;
        var first=(await h.A.GetFromJsonAsync<HistoryPage>(route+"?pageSize=100"))!;
        var second=(await h.A.GetFromJsonAsync<HistoryPage>(route+"?pageSize=100&page=2"))!;
        var third=(await h.A.GetFromJsonAsync<HistoryPage>(route+"?pageSize=100&page=3"))!;
        Assert.Equal(200,defaultPage.Total); Assert.Equal(20,defaultPage.PageSize); Assert.Equal(20,defaultPage.Items.Count);
        Assert.Equal(100,first.Items.Count); Assert.Equal(100,second.Items.Count); Assert.Empty(third.Items);
        Assert.Equal(200,first.Items.Concat(second.Items).Select(t=>t.Id).Distinct().Count());
        Assert.Equal(defaultPage.Items,first.Items.Take(20));
        Assert.Equal(HttpStatusCode.BadRequest,(await h.A.GetAsync(route+"?pageSize=101")).StatusCode);
        output.WriteLine("REP-08 API: 200 records; default20=20; max100 pages=100/100/0; unique IDs=200; pageSize101=400.");
        await using var connection=await TestDatabase.OpenVerifiedAsync(); await using var tx=await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
        await using(var mode=new NpgsqlCommand("SET TRANSACTION READ ONLY",connection,tx)) await mode.ExecuteNonQueryAsync();
        var samples=new Dictionary<string,string>
        {
            ["account-history"]="""
                SELECT "Id","Amount","CompletedAt" FROM yui."Transactions"
                WHERE "Status" IN ('Success','Failed') AND "CompletedAt">=@start AND "CompletedAt"<@end
                  AND ("SourceAccountId"=@account OR "TargetAccountId"=@account)
                ORDER BY "CompletedAt" DESC,"Id" DESC OFFSET 0 LIMIT 20
                """,
            ["date-summary"]="""
                SELECT COALESCE(sum(CASE WHEN "Status"='Success' AND "Type"='Deposit' THEN "Amount" ELSE 0 END),0),
                       COALESCE(sum(CASE WHEN "Status"='Success' AND "Type"='Withdrawal' THEN "Amount" ELSE 0 END),0),
                       COALESCE(sum(CASE WHEN "Status"='Success' AND "Type"='Transfer' THEN "Amount" ELSE 0 END),0),
                       count(*) FILTER(WHERE "Status"='Success'),count(*) FILTER(WHERE "Status"='Failed')
                FROM yui."Transactions" WHERE "Status" IN ('Success','Failed') AND "CompletedAt">=@start AND "CompletedAt"<@end
                """,
            ["account-reconciliation"]="""
                SELECT a."Id",a."Balance",COALESCE(sum(CASE WHEN t."TargetAccountId"=a."Id" THEN t."Amount" ELSE 0 END - CASE WHEN t."SourceAccountId"=a."Id" THEN t."Amount" ELSE 0 END),0)
                FROM yui."Accounts" a LEFT JOIN yui."Transactions" t ON t."Status"='Success' AND (t."SourceAccountId"=a."Id" OR t."TargetAccountId"=a."Id")
                WHERE a."Id"=@account GROUP BY a."Id",a."Balance"
                """
        };
        var folder=Path.Combine(FeatureFactory.Root,"TestResults","task007-query-plans"); Directory.CreateDirectory(folder);
        foreach(var sample in samples)
        {
            await using var command=new NpgsqlCommand("EXPLAIN (ANALYZE,BUFFERS,FORMAT TEXT) "+sample.Value,connection,tx) {CommandTimeout=60};
            command.Parameters.AddWithValue("account",h.AccountA.Id); command.Parameters.AddWithValue("start",start); command.Parameters.AddWithValue("end",start.AddDays(1));
            var lines=new List<string>(); await using(var reader=await command.ExecuteReaderAsync()) while(await reader.ReadAsync()) lines.Add(reader.GetString(0));
            var plan=Regex.Replace(string.Join(Environment.NewLine,lines),"[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}","<synthetic-uuid>");
            Assert.Contains("actual time=",plan); Assert.Contains("Execution Time:",plan);
            File.WriteAllText(Path.Combine(folder,sample.Key+".txt"),plan);
            output.WriteLine($"{sample.Key}; synthetic account transactions=200; READ ONLY/REPEATABLE READ;\n{plan}");
        }
        await using var index=new NpgsqlCommand("SELECT count(*) FROM pg_indexes WHERE schemaname='yui' AND tablename='Transactions' AND indexname='IX_Transactions_CompletedAt_Id'",connection,tx);
        Assert.Equal(1L,await index.ExecuteScalarAsync());
        // No planner switches, forced index, ANALYZE mutation, cleanup or capacity assertion.
    }
}
