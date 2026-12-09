using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using FinCore.Infrastructure.Database;
using System.Diagnostics;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using NpgsqlTypes;
using FinCore.Application;
using FinCore.Domain;
using FinCore.Infrastructure.Identity;

var root=Path.GetFullPath(args[0]);
var reuse=args.Length==2;
using var saved=reuse ? JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetFullPath(args[1]),"seed.json"))) : null;
if(!File.Exists(Path.Combine(root,"FinCore.slnx"))) throw new InvalidOperationException("Invalid workspace.");
var config=LocalConfiguration.Load(root,"test");
var connection=new NpgsqlConnection(config.RuntimeConnection); await connection.OpenAsync();
await using(var guard=new NpgsqlCommand("SELECT current_database()='yui_test' AND current_user='yui_test_runtime' AND marker='yui_test-foundation-v1' FROM yui_environment.identity WHERE database_name=current_database()",connection))
    if(await guard.ExecuteScalarAsync() is not true) throw new InvalidOperationException("Refusing benchmark target.");
var folder=Path.Combine(root,"TestResults","task008-performance",DateTime.UtcNow.ToString("yyyyMMddHHmmss")); Directory.CreateDirectory(folder);
var run=reuse ? saved!.RootElement.GetProperty("run").GetString()! : Guid.NewGuid().ToString("N");
if(!reuse)
{
    using var prior=new NpgsqlCommand("SELECT count(*) FROM yui.\"AspNetUsers\" WHERE \"UserName\" LIKE 'perf-%'",connection);
    if((long)prior.ExecuteScalar()!>0)throw new InvalidOperationException("Existing fixture: explicit reuse folder required; refusing automatic reseed.");
}
using var admin=new HttpClient{BaseAddress=new("http://127.0.0.1:5080"),Timeout=TimeSpan.FromSeconds(90)};
string Secret(string name)=>File.ReadAllText(Path.Combine(root,".local","secrets",name)).Trim();
using(var response=await admin.PostAsJsonAsync("api/v1/auth/login",new{username=Secret("test-admin-login"),password=Secret("test-admin-password")}))
{
    if(!response.IsSuccessStatusCode) throw new InvalidOperationException("Benchmark admin authentication failed; details suppressed.");
    admin.DefaultRequestHeaders.Authorization=new("Bearer",(await response.Content.ReadFromJsonAsync<LoginResult>())!.AccessToken);
}
var clients=new List<HttpClient>();var users=new List<Guid>();var accounts=new List<Guid>();
for(var i=0;i<100;i++)
{
    var username="perf-"+run+"-"+i; var password="Aa1!"+Guid.NewGuid().ToString("N");
    Guid customerId;
    if(reuse)
    {
        using var find=new NpgsqlCommand("SELECT c.\"Id\" FROM yui.\"Customers\" c JOIN yui.\"AspNetUsers\" u ON u.\"Id\"=c.\"UserId\" WHERE u.\"UserName\"=@name",connection);
        find.Parameters.AddWithValue("name",username);customerId=(Guid)(await find.ExecuteScalarAsync())!;
    }
    else
    {
        using var created=await admin.PostAsJsonAsync("api/v1/customers",new{username,password,firstName="Synthetic",lastName="Benchmark"});
        if(!created.IsSuccessStatusCode)throw new InvalidOperationException("Synthetic customer setup failed.");
        customerId=(await created.Content.ReadFromJsonAsync<CustomerView>())!.Id;
    }
    await using var lookup=new NpgsqlCommand("SELECT \"Id\" FROM yui.\"AspNetUsers\" WHERE \"UserName\"=@name",connection);lookup.Parameters.AddWithValue("name",username);
    var user=(Guid)(await lookup.ExecuteScalarAsync())!;users.Add(user);
    var token=new JwtSecurityToken(LocalConfiguration.Issuer,LocalConfiguration.Audience,[new("sub",user.ToString()),new("role","Customer")],DateTime.UtcNow.AddMinutes(-1),DateTime.UtcNow.AddHours(1),new SigningCredentials(new SymmetricSecurityKey(config.SigningKey),SecurityAlgorithms.HmacSha256));
    var client=new HttpClient{BaseAddress=admin.BaseAddress,Timeout=TimeSpan.FromSeconds(90)};client.DefaultRequestHeaders.Authorization=new("Bearer",new JwtSecurityTokenHandler().WriteToken(token));clients.Add(client);
    for(var a=0;a<2;a++)
    {
        if(reuse)
        {
            using var find=new NpgsqlCommand("SELECT \"Id\" FROM yui.\"Accounts\" WHERE \"CustomerId\"=@customer ORDER BY \"CreatedAt\",\"Id\" OFFSET @offset LIMIT 1",connection);
            find.Parameters.AddWithValue("customer",customerId);find.Parameters.AddWithValue("offset",a);accounts.Add((Guid)(await find.ExecuteScalarAsync())!);
        }
        else
        {
            using var response=await admin.PostAsJsonAsync($"api/v1/customers/{customerId}/accounts",new{});
            if(!response.IsSuccessStatusCode)throw new InvalidOperationException("Synthetic account setup failed.");
            accounts.Add((await response.Content.ReadFromJsonAsync<AccountView>())!.Id);
        }
    }
}
if(reuse)
{
    using var verify=new NpgsqlCommand("SELECT count(*)=100000 AND count(*) FILTER(WHERE \"TargetAccountId\"=@hot AND \"Type\"='Deposit')=50000 AND bool_and(\"Status\"='Success') FROM yui.\"Transactions\" WHERE \"IdempotencyKey\" LIKE @prefix",connection);
    verify.Parameters.AddWithValue("hot",accounts[0]);verify.Parameters.AddWithValue("prefix",run+"-seed-%");
    if(await verify.ExecuteScalarAsync() is not true)throw new InvalidOperationException("Existing seed/account mapping invalid; refusing workload changes.");
}
long Size(){using var cmd=new NpgsqlCommand("SELECT pg_database_size(current_database())",connection);return(long)cmd.ExecuteScalar()!;}
var sizeBefore=Size();var year=reuse ? saved!.RootElement.GetProperty("year").GetInt32() : 2200;
while(!reuse)
{
    using var empty=new NpgsqlCommand("SELECT NOT EXISTS(SELECT 1 FROM yui.\"Transactions\" WHERE \"CompletedAt\">=@start AND \"CompletedAt\"<@end)",connection);
    empty.Parameters.AddWithValue("start",new DateTime(year,6,1,0,0,0,DateTimeKind.Utc).AddHours(-3));empty.Parameters.AddWithValue("end",new DateTime(year,6,2,0,0,0,DateTimeKind.Utc).AddHours(-3));
    if(empty.ExecuteScalar() is true) break;year++;
}
var start=new DateTime(year,6,1,0,0,0,DateTimeKind.Utc).AddHours(-3);Guid detail=Guid.Empty;
if(!reuse) for(var batch=0;batch<100;batch++)
{
    await using var tx=await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
    for(var j=0;j<1000;j++)
    {
        var n=batch*1000+j;var index=n<50000 ? 0 : 1+(n%199);
        var type=n<80000 ? FinancialType.Deposit : n<90000 ? FinancialType.Withdrawal : FinancialType.Transfer;
        Guid? source=type==FinancialType.Deposit ? null : accounts[index];
        Guid? target=type==FinancialType.Withdrawal ? null : type==FinancialType.Transfer ? accounts[1+(index%199)] : accounts[index];
        var amount=type==FinancialType.Deposit ? 1m : type==FinancialType.Withdrawal ? .5m : .25m;
        var request=new FinancialRequest(type,source,target,amount,"TRY");var id=Guid.NewGuid();if(n==0)detail=id;
        await using var cmd=new NpgsqlCommand("""
            INSERT INTO yui."Transactions" ("Id","TransactionNumber","Type","SourceAccountId","TargetAccountId","Amount","Currency","RequesterId","IdempotencyKey","Fingerprint","CreatedAt")
            VALUES (@id,@number,@type,@source,@target,@amount,'TRY',@requester,@key,@fingerprint,@time);
            SELECT 1 FROM yui."Accounts" WHERE "Id"=@source OR "Id"=@target ORDER BY "Id" FOR UPDATE;
            SELECT yui.apply_financial_leg(@id,@source) WHERE @source IS NOT NULL;
            SELECT yui.apply_financial_leg(@id,@target) WHERE @target IS NOT NULL;
            UPDATE yui."Transactions" SET "Status"='Success',"CompletedAt"=@time,"HttpStatus"=200 WHERE "Id"=@id;
            """,connection,tx){CommandTimeout=60};
        cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("number",Guid.NewGuid());cmd.Parameters.AddWithValue("type",type.ToString());
        cmd.Parameters.AddWithValue("source",NpgsqlDbType.Uuid,(object?)source??DBNull.Value);cmd.Parameters.AddWithValue("target",NpgsqlDbType.Uuid,(object?)target??DBNull.Value);
        cmd.Parameters.AddWithValue("amount",amount);cmd.Parameters.AddWithValue("requester",users[index/2]);cmd.Parameters.AddWithValue("key",run+"-seed-"+n);cmd.Parameters.AddWithValue("fingerprint",request.Fingerprint);cmd.Parameters.AddWithValue("time",start.AddSeconds(n%86400));
        await cmd.ExecuteNonQueryAsync();
    }
    await tx.CommitAsync();
    if(batch%10==9){Console.WriteLine($"Seed committed {(batch+1)*1000}/100000");if(Size()-sizeBefore>2L*1024*1024*1024)throw new InvalidOperationException("Storage cap reached.");}
}
var dates=$"startDate={year}-06-01&endDate={year}-06-02";
var known=(await admin.GetFromJsonAsync<SummaryReport>("api/v1/reports/summary?"+dates))!;
if(known.Totals!=new ReportTotals(80000,5000,2500,100000,0)) throw new InvalidOperationException("Independent seed totals failed.");
File.WriteAllText(Path.Combine(folder,"seed.json"),JsonSerializer.Serialize(new{run,customers=100,accounts=200,records=100000,hotRecords=50000,year,expected=known.Totals,sizeGrowthBytes=Size()-sizeBefore}));
var maxActive=0;var maxWaiters=0;var samples=0;var pids=new HashSet<int>();using var monitoring=new CancellationTokenSource();
var monitorTask=Task.Run(async()=>
{
    await using var monitor=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(config.RuntimeConnection){Pooling=false,ApplicationName="YuiPerformanceMonitor"}.ConnectionString);await monitor.OpenAsync();
    while(!monitoring.IsCancellationRequested)
    {
        await using var command=new NpgsqlCommand("SELECT count(*) FILTER(WHERE state='active')::int,count(*) FILTER(WHERE wait_event_type='Lock')::int,COALESCE(array_agg(pid),'{}'::int[]) FROM pg_stat_activity WHERE usename='yui_test_runtime' AND application_name='YuiApi'",monitor);
        await using(var reader=await command.ExecuteReaderAsync()){await reader.ReadAsync();maxActive=Math.Max(maxActive,reader.GetInt32(0));maxWaiters=Math.Max(maxWaiters,reader.GetInt32(1));foreach(var pid in reader.GetFieldValue<int[]>(2))pids.Add(pid);samples++;}
        await Task.Delay(25);
    }
});
var results=new List<object>();
async Task<decimal> Balance(int a)
{
    using var c=new NpgsqlCommand("SELECT \"Balance\" FROM yui.\"Accounts\" WHERE \"Id\"=@id",connection);c.Parameters.AddWithValue("id",accounts[a]);return(decimal)(await c.ExecuteScalarAsync())!;
}
async Task<HttpResponseMessage> Money(int owner,string operation,decimal amount,string key,int source,int target)
{
    object payload=operation=="transfer" ? new{sourceAccountId=accounts[source],targetAccountId=accounts[target],amount,currency="TRY"} : new{accountId=accounts[source],amount,currency="TRY"};
    var request=new HttpRequestMessage(HttpMethod.Post,"api/v1/transactions/"+operation){Content=JsonContent.Create(payload)};request.Headers.Add("Idempotency-Key",key);return await clients[owner].SendAsync(request);
}
async Task Reset(int owner,int a,decimal value)
{
    var balance=await Balance(a);if(balance>0){using var r=await Money(owner,"withdraw",balance,Guid.NewGuid().ToString("N"),a,a);r.EnsureSuccessStatusCode();}
    if(value>0){using var r=await Money(owner,"deposit",value,Guid.NewGuid().ToString("N"),a,a);r.EnsureSuccessStatusCode();}
}
async Task Audit()
{
    var report=(await admin.GetFromJsonAsync<ReconciliationReport>("api/v1/reports/reconciliation"))!;if(!report.Matches)throw new InvalidOperationException("Reconciliation failed.");
    using var c=new NpgsqlCommand("SELECT count(*) FROM yui.\"Transactions\" WHERE \"Status\"='Pending'",connection);if((long)(await c.ExecuteScalarAsync())! !=0)throw new InvalidOperationException("Durable Pending.");
}
var ownerIndex=1;
if(!reuse) foreach(var concurrency in new[]{10,50,100})foreach(var scenario in new[]{"A","B","C","D"})for(var repetition=0;repetition<=3;repetition++)
{
    var owner=ownerIndex++%100;var a=owner*2;var b=a+1;await Reset(owner,a,1000);await Reset(owner,b,0);
    var prefix=run+"-"+scenario+"-"+concurrency+"-"+repetition;var latencies=new double[100];var statuses=new int[100];var codes=new string?[100];
    using var slots=new SemaphoreSlim(concurrency);var go=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var timer=Stopwatch.StartNew();
    var tasks=Enumerable.Range(0,100).Select(async i=>{await go.Task;await slots.WaitAsync();var watch=Stopwatch.StartNew();try{using var response=await Money(owner,scenario=="A" ? "deposit" : scenario=="C" ? "transfer" : "withdraw",scenario=="A" ? 10 : scenario=="D" ? 100 : 20,prefix+(scenario=="D" ? "same" : i),a,b);statuses[i]=(int)response.StatusCode;if(statuses[i]!=200){var json=await response.Content.ReadFromJsonAsync<JsonElement>();codes[i]=json.GetProperty("code").GetString();}}finally{latencies[i]=watch.Elapsed.TotalMilliseconds;slots.Release();}}).ToArray();go.SetResult();await Task.WhenAll(tasks);timer.Stop();
    var success=statuses.Count(s=>s==200);var business=codes.Count(c=>c=="insufficient_funds");var technical=100-success-business;
    var source=await Balance(a);var target=await Balance(b);var expected=scenario=="A" ? 2000 : scenario=="D" ? 900 : 0;
    using var records=new NpgsqlCommand("SELECT count(*) FROM yui.\"Transactions\" WHERE \"IdempotencyKey\" LIKE @prefix",connection);records.Parameters.AddWithValue("prefix",prefix+"%");var count=(long)(await records.ExecuteScalarAsync())!;
    var correct=technical==0 && source==expected && target==(scenario=="C" ? 1000 : 0) && success==(scenario is "B" or "C" ? 50 : 100) && count==(scenario=="D" ? 1 : 100);await Audit();
    Array.Sort(latencies);double P(double q)=>latencies[(int)Math.Ceiling(q*100)-1];
    var row=new{scenario,concurrency,repetition,warmup=repetition==0,requests=100,success,business,technical,logicalRecords=count,source,target,correct,wallSeconds=timer.Elapsed.TotalSeconds,rps=100/timer.Elapsed.TotalSeconds,financialOpsPerSecond=(scenario=="D" ? 1 : success)/timer.Elapsed.TotalSeconds,p50=P(.5),p95=P(.95),p99=P(.99),max=latencies[^1],retryCount="not instrumented"};results.Add(row);
    File.WriteAllText(Path.Combine(folder,"financial.json"),JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine($"{scenario} c{concurrency} rep{repetition}: correct={correct}, p95={P(.95):F2}ms");
    if(!correct || repetition>0 && (P(.95)>(concurrency==10 ? 2000 : concurrency==50 ? 5000 : 10000) || P(.99)>15000))throw new InvalidOperationException("Benchmark correctness/local latency gate failed; evidence retained.");
}
// Additional measured workloads; each run resets only its synthetic accounts through HTTP.
foreach(var concurrency in new[]{10,50,100}) foreach(var workload in new[]{"shared","independent","mixed","opposite","report-writes"}) for(var repetition=0;repetition<=3;repetition++)
{
    var owner=1+(ownerIndex++%99);var a=owner*2;var b=a+1;
    var distributed=workload is "independent" or "mixed";
    var expectedBalances=new Dictionary<int,decimal>();
    foreach(var who in distributed ? Enumerable.Range(50,50) : new[]{owner})
    {
        await Reset(who,who*2,1000);await Reset(who,who*2+1,workload=="opposite" ? 1000 : 0);
        expectedBalances[who*2]=1000;expectedBalances[who*2+1]=workload=="opposite" ? 1000 : 0;
    }
    var prefix=run+"-extra-"+Guid.NewGuid().ToString("N");
    var operations=new List<(int Owner,string Operation,decimal Amount,int Source,int Target)>();
    for(var i=0;i<100;i++)
    {
        var who=distributed ? 50+i%50 : owner;var source=who*2;var target=source+1;
        var op=workload=="opposite" || workload=="mixed" && i%3==2 ? "transfer" : workload=="mixed" && i%3==1 ? "withdraw" : "deposit";
        var amount=op=="transfer" ? 3m : op=="withdraw" ? 5m : 10m;
        if(workload=="opposite" && i%2==1)(source,target)=(target,source);
        if(op=="deposit")expectedBalances[source]+=amount;else expectedBalances[source]-=amount;
        if(op=="transfer")expectedBalances[target]+=amount;
        operations.Add((who,op,amount,source,target));
    }
    var latency=new double[100];var status=new int[100];using var slots=new SemaphoreSlim(concurrency);
    var go=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var watchAll=Stopwatch.StartNew();
    var tasks=operations.Select(async (op,i)=>{await go.Task;await slots.WaitAsync();var watch=Stopwatch.StartNew();try{using var response=await Money(op.Owner,op.Operation,op.Amount,prefix+"-"+i,op.Source,op.Target);status[i]=(int)response.StatusCode;await response.Content.ReadAsByteArrayAsync();}finally{latency[i]=watch.Elapsed.TotalMilliseconds;slots.Release();}}).ToArray();
    var readTask=workload=="report-writes" ? Task.Run(async()=>{await go.Task;for(var i=0;i<10;i++){using var response=await admin.GetAsync("api/v1/reports/reconciliation");response.EnsureSuccessStatusCode();var r=await response.Content.ReadFromJsonAsync<ReconciliationReport>();if(r?.Matches!=true)throw new InvalidOperationException("Concurrent snapshot mismatch.");}}) : Task.CompletedTask;
    go.SetResult();await Task.WhenAll(tasks);await readTask;watchAll.Stop();
    using var recordQuery=new NpgsqlCommand("SELECT count(*),count(*) FILTER(WHERE \"Status\"='Success'),count(*) FILTER(WHERE \"Status\"='Failed') FROM yui.\"Transactions\" WHERE \"IdempotencyKey\" LIKE @prefix",connection);recordQuery.Parameters.AddWithValue("prefix",prefix+"-%");
    long logicalRecords,successRecords,failedRecords;await using(var reader=await recordQuery.ExecuteReaderAsync()){await reader.ReadAsync();logicalRecords=reader.GetInt64(0);successRecords=reader.GetInt64(1);failedRecords=reader.GetInt64(2);}
    var correct=status.All(s=>s==200) && logicalRecords==100 && successRecords==100 && failedRecords==0;foreach(var pair in expectedBalances)correct &= await Balance(pair.Key)==pair.Value;
    await Audit();Array.Sort(latency);double P(double q)=>latency[(int)Math.Ceiling(q*100)-1];
    results.Add(new{scenario=workload,concurrency,repetition,warmup=repetition==0,requests=workload=="report-writes" ? 110 : 100,financialRequests=100,reportReadRequests=workload=="report-writes" ? 10 : 0,logicalRecords,successRecords,failedRecords,success=status.Count(s=>s==200),business=0,technical=status.Count(s=>s!=200),correct,wallSeconds=watchAll.Elapsed.TotalSeconds,rps=(workload=="report-writes" ? 110 : 100)/watchAll.Elapsed.TotalSeconds,financialOpsPerSecond=100/watchAll.Elapsed.TotalSeconds,p50=P(.5),p95=P(.95),p99=P(.99),max=latency[^1]});
    File.WriteAllText(Path.Combine(folder,"financial.json"),JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine($"{workload} c{concurrency} rep{repetition}: correct={correct}, p95={P(.95):F2}ms");
    if(!correct || repetition>0 && (P(.95)>(concurrency==10 ? 2000 : concurrency==50 ? 5000 : 10000) || P(.99)>15000))throw new InvalidOperationException("Additional workload gate failed; evidence retained.");
}
monitoring.Cancel();await monitorTask;
File.WriteAllText(Path.Combine(folder,"database-observation.json"),JsonSerializer.Serialize(new{maxActive,maxWaiters,distinctApiBackends=pids.Count,samples,intervalMs=25,generatorCpuSeconds=Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds,generatorWorkingSet=Process.GetCurrentProcess().WorkingSet64}));
if(!reuse) {
var endpoints=new Dictionary<string,string>{["history-first"]=$"accounts/{accounts[0]}/transactions?pageSize=100",["history-middle"]=$"accounts/{accounts[0]}/transactions?pageSize=100&page=250",["history-deep"]=$"accounts/{accounts[0]}/transactions?pageSize=100&page=500",["history-default"]=$"accounts/{accounts[0]}/transactions",["history-filter"]=$"accounts/{accounts[0]}/transactions?type=Deposit&minAmount=1&maxAmount=1&pageSize=100",["detail"]=$"transactions/{detail}",["daily"]="reports/daily?"+dates,["weekly"]="reports/weekly?"+dates,["monthly"]="reports/monthly?"+dates,["summary"]="reports/summary?"+dates,["statistics"]="reports/transaction-statistics?"+dates,["account"]=$"accounts/{accounts[0]}/reports?"+dates,["reconciliation"]="reports/reconciliation"};
var readIds=new Dictionary<string,Guid[]>();var reads=new List<object>();foreach(var endpoint in endpoints)for(var rep=0;rep<=3;rep++)
{
    var watch=Stopwatch.StartNew();using var response=await admin.GetAsync("api/v1/"+endpoint.Value);var content=await response.Content.ReadAsByteArrayAsync();watch.Stop();
    var jsonOptions=new JsonSerializerOptions(JsonSerializerDefaults.Web);
    if(endpoint.Key.StartsWith("history",StringComparison.Ordinal))
    {
        var page=JsonSerializer.Deserialize<HistoryPage>(content,jsonOptions)!;var expectedCount=endpoint.Key=="history-default" ? 20 : 100;
        if(page.Total!=50000 || page.Items.Count!=expectedCount || page.Items.Any(t=>t.Amount!=1 || t.Type!="Deposit"))throw new InvalidOperationException("History dataset validation failed.");
        var ids=page.Items.Select(t=>t.Id).ToArray();if(readIds.TryGetValue(endpoint.Key,out var prior) && !prior.SequenceEqual(ids))throw new InvalidOperationException("Non-deterministic unchanged history.");readIds[endpoint.Key]=ids;
    }
    else if(endpoint.Key is "summary" or "statistics")
    {if(JsonSerializer.Deserialize<SummaryReport>(content,jsonOptions)!.Totals!=known.Totals)throw new InvalidOperationException("Reporting totals changed.");}
    else if(endpoint.Key is "daily" or "weekly" or "monthly")
    {var groups=JsonSerializer.Deserialize<GroupedReport>(content,jsonOptions)!;if(groups.Items.Count!=1 || groups.Items[0].Totals!=known.Totals)throw new InvalidOperationException("Grouped totals changed.");}
    else if(endpoint.Key=="account")
    {if(JsonSerializer.Deserialize<SummaryReport>(content,jsonOptions)!.Totals!=new ReportTotals(50000,0,0,50000,0))throw new InvalidOperationException("Account report failed.");}
    else if(endpoint.Key=="reconciliation" && JsonSerializer.Deserialize<ReconciliationReport>(content,jsonOptions)?.Matches!=true)throw new InvalidOperationException("Measured reconciliation failed.");
    reads.Add(new{scenario=endpoint.Key,repetition=rep,warmup=rep==0,status=(int)response.StatusCode,milliseconds=watch.Elapsed.TotalMilliseconds,responseBytes=content.Length});
    File.WriteAllText(Path.Combine(folder,"reporting.json"),JsonSerializer.Serialize(reads,new JsonSerializerOptions{WriteIndented=true}));
    if(!response.IsSuccessStatusCode || watch.Elapsed.TotalMilliseconds>(endpoint.Key=="reconciliation" ? 15000 : 5000))throw new InvalidOperationException("Reporting latency gate failed; evidence retained.");
}
// Capture actual EF authorized/redacted deep-page command, not a simplified template.
var capture=new QueryCapture();
await using(var context=new FinCoreDbContext(new DbContextOptionsBuilder<FinCoreDbContext>().UseNpgsql(config.RuntimeConnection).AddInterceptors(capture).Options))
{
    var queries=new ReportingQueries(context,new(30,60,1000),new ReportingObserver());
    var page=await queries.History(accounts[0],users[0],false,HistoryFilter.Parse(null,null,null,null,null,page:500,pageSize:100),CancellationToken.None);
    if(page.Total!=50000 || page.Items.Count!=100)throw new InvalidOperationException("Deep-page independent row count failed.");
}
var code=File.ReadAllText(Path.Combine(root,"src","FinCore.Infrastructure","Database","ReportingQueries.cs"));
var begin=code.IndexOf("/* yui_reconcile_totals */",StringComparison.Ordinal);var end=code.IndexOf("\"\"\");",begin,StringComparison.Ordinal);
var reconcile=new NpgsqlCommand(code.Substring(begin,end-begin));reconcile.Parameters.AddWithValue("account",NpgsqlDbType.Uuid,DBNull.Value);capture.Commands.Add(reconcile);
await using(var transaction=await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead))
{
    await using(var mode=new NpgsqlCommand("SET TRANSACTION READ ONLY",connection,transaction))await mode.ExecuteNonQueryAsync();
    for(var i=0;i<capture.Commands.Count;i++)
    {
        using var command=capture.Commands[i];command.CommandText="EXPLAIN (ANALYZE,BUFFERS,FORMAT TEXT) "+command.CommandText;command.Connection=connection;command.Transaction=transaction;command.CommandTimeout=60;
        var lines=new List<string>();await using(var reader=await command.ExecuteReaderAsync())while(await reader.ReadAsync())lines.Add(reader.GetString(0));
        File.WriteAllLines(Path.Combine(folder,"actual-plan-"+i+".txt"),lines);
    }
    await transaction.RollbackAsync();
}
}
await Audit();File.WriteAllText(Path.Combine(folder,"dataset.json"),JsonSerializer.Serialize(new{run,reusedFixture=reuse,customers=100,accounts=200,records=100000,hotRecords=50000,year,sizeGrowthBytes=Size()-sizeBefore,expected=new{inflow=80000,outflow=5000,internalVolume=2500,net=75000},hosting="separate loopback Kestrel process",percentiles="nearest rank, response headers/body latency; warmups excluded",limitations="Warmups excluded; sampled global PostgreSQL wait observation, retry count not instrumented; CPU is generator process observation; no production capacity claim"},new JsonSerializerOptions{WriteIndented=true}));
foreach(var client in clients)client.Dispose();await connection.DisposeAsync();Console.WriteLine("PERFORMANCE_COMPLETED: "+folder);

sealed class QueryCapture:DbCommandInterceptor
{
    internal List<NpgsqlCommand> Commands {get;}=[];
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,CommandEventData data,InterceptionResult<DbDataReader> result,CancellationToken token=default)
    {
        if(command.CommandText.Contains("Transactions",StringComparison.Ordinal))
        {
            var copy=new NpgsqlCommand(command.CommandText);foreach(NpgsqlParameter parameter in command.Parameters)copy.Parameters.Add((NpgsqlParameter)((ICloneable)parameter).Clone());Commands.Add(copy);
        }
        return ValueTask.FromResult(result);
    }
}
