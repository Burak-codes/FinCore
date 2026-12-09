using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using FinCore.Domain;
using FinCore.Infrastructure.Database;

namespace FinCore.IntegrationTests;

[Trait("Category","Financial")]
public sealed class FinancialRecordTests
{
    [Fact]
    public async Task TerminalRecordsAreImmutableInApplicationRuntimeAndMigrationRoles()
    {
        using var h=await FinanceHarness.Create(); var result=await h.Success("deposit",10,h.Prefix);
        using(var scope=h.Factory.Services.CreateScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<FinCoreDbContext>(); var record=await db.Transactions.SingleAsync(x=>x.Id==result.Id);
            Assert.Throws<InvalidOperationException>(()=>record.Complete("account_inactive"));
            db.Entry(record).Property(x=>x.FailureCode).CurrentValue="account_inactive";
            await Assert.ThrowsAsync<InvalidOperationException>(()=>db.SaveChangesAsync());
            Assert.Throws<InvalidOperationException>(()=>db.SaveChanges());
        }
        await using var runtime=await TestDatabase.OpenVerifiedAsync();
        await Rejected(runtime,"UPDATE yui.\"Transactions\" SET \"Status\"=\"Status\" WHERE \"Id\"=@id",result.Id,"55000");
        await Rejected(runtime,"DELETE FROM yui.\"Transactions\" WHERE \"Id\"=@id",result.Id,"42501");
        await Rejected(runtime,"UPDATE yui.\"Accounts\" SET \"Balance\"=\"Balance\" WHERE \"Id\"=@id",h.AccountA.Id,"42501");
        await Rejected(runtime,"CREATE TABLE yui.runtime_financial_ddl_probe(id integer)",result.Id,"42501");
        await using var migration=await OpenMigrationVerified();
        await Rejected(migration,"UPDATE yui.\"Transactions\" SET \"Status\"=\"Status\" WHERE \"Id\"=@id",result.Id,"55000");
        await Rejected(migration,"DELETE FROM yui.\"Transactions\" WHERE \"Id\"=@id",result.Id,"55000");
        await Rejected(migration,"DELETE FROM yui.\"Accounts\" WHERE \"Id\"=@id",h.AccountA.Id,"23001");
        await h.Reconcile();
    }

    [Theory]
    [InlineData("amount", "23514")][InlineData("currency","23514")][InlineData("shape","23514")]
    [InlineData("number","23505")][InlineData("id","23514")][InlineData("key","23514")]
    [InlineData("fingerprint","23514")][InlineData("status","23514")][InlineData("false-success","23514")]
    [InlineData("null-terminal","23514")][InlineData("overflow","22003")][InlineData("nan","23514")]
    public async Task DatabaseConstraintsRejectInvalidFinancialRecords(string mode,string sqlState)
    {
        using var h=await FinanceHarness.Create(); var existing=await h.Success("deposit",1);
        await using var connection=await OpenMigrationVerified(); await using var tx=await connection.BeginTransactionAsync();
        await using var command=Insert(connection,tx,h.UserA,h.AccountA.Id,h.Prefix);
        if(mode=="amount") command.Parameters["amount"].Value=0m;
        if(mode=="currency") command.Parameters["currency"].Value="USD";
        if(mode=="shape") command.Parameters["type"].Value="Transfer";
        if(mode=="number") command.Parameters["number"].Value=existing.TransactionNumber;
        if(mode=="id") command.Parameters["id"].Value=Guid.Empty;
        if(mode=="key") command.Parameters["key"].Value="invalid key";
        if(mode=="fingerprint") command.Parameters["fingerprint"].Value="not-a-sha256";
        if(mode=="overflow") command.Parameters["amount"].Value=Money.Maximum+0.01m;
        if(mode=="nan") command.CommandText=command.CommandText.Replace("@amount","'NaN'::numeric");
        if(mode is "status" or "false-success" or "null-terminal")
        {
            command.CommandText="""
                INSERT INTO yui."Transactions" ("Id","TransactionNumber","Type","TargetAccountId","Amount","Currency","RequesterId","IdempotencyKey","Fingerprint","CreatedAt","Status","CompletedAt","HttpStatus")
                VALUES (@id,@number,@type,@account,@amount,@currency,@user,@key,@fingerprint,now(),@status,@completed,@http)
                """;
            command.Parameters.AddWithValue("status",mode=="status" ? "Unsupported" : "Success");
            command.Parameters.AddWithValue("completed",NpgsqlTypes.NpgsqlDbType.TimestampTz,mode=="null-terminal" ? DBNull.Value : DateTime.UtcNow.AddSeconds(1));
            command.Parameters.AddWithValue("http",200);
        }
        var error=await Assert.ThrowsAsync<PostgresException>(()=>command.ExecuteNonQueryAsync()); Assert.Equal(sqlState,error.SqlState);
        await tx.RollbackAsync(); Assert.Empty(await h.Records(h.Prefix));
    }

    [Fact]
    public async Task DirectRuntimeAccountInsertCannotCreateUnrecordedMoney()
    {
        using var h=await FinanceHarness.Create(); await using var connection=await TestDatabase.OpenVerifiedAsync();
        foreach(var amount in new[]{"1","'NaN'::numeric"})
        {
            await using var tx=await connection.BeginTransactionAsync();
            var sql=amount=="1"
                ? "INSERT INTO yui.\"Accounts\" (\"Id\",\"CustomerId\",\"AccountNumber\",\"Balance\",\"Currency\",\"IsActive\",\"CreatedAt\") VALUES (@id,@customer,@number,1,'TRY',true,now())"
                : "INSERT INTO yui.\"Accounts\" (\"Id\",\"CustomerId\",\"AccountNumber\",\"Balance\",\"Currency\",\"IsActive\",\"CreatedAt\") VALUES (@id,@customer,@number,'NaN'::numeric,'TRY',true,now())";
            await using var command=new NpgsqlCommand(sql,connection,tx);
            command.Parameters.AddWithValue("id",Guid.NewGuid()); command.Parameters.AddWithValue("customer",h.AccountA.CustomerId);
            command.Parameters.AddWithValue("number","YUI"+Guid.NewGuid().ToString("N"));
            Assert.Equal("23514",(await Assert.ThrowsAsync<PostgresException>(()=>command.ExecuteNonQueryAsync())).SqlState);
            await tx.RollbackAsync();
        }
        await h.Reconcile();
    }

    [Fact]
    public async Task PendingCannotCommitAndFinancialLegCannotBeAppliedTwice()
    {
        using var h=await FinanceHarness.Create(); await using var connection=await TestDatabase.OpenVerifiedAsync();
        await using(var tx=await connection.BeginTransactionAsync())
        {
            await using var insert=Insert(connection,tx,h.UserA,h.AccountA.Id,h.Prefix);
            await insert.ExecuteNonQueryAsync();
            Assert.Equal("23514",(await Assert.ThrowsAsync<PostgresException>(()=>tx.CommitAsync())).SqlState);
        }
        Assert.Empty(await h.Records(h.Prefix));
        await using(var tx=await connection.BeginTransactionAsync())
        {
            await using var insert=Insert(connection,tx,h.UserA,h.AccountA.Id,h.Prefix); await insert.ExecuteNonQueryAsync();
            await using var leg=new NpgsqlCommand("SELECT yui.apply_financial_leg(@id,@account)",connection,tx);
            leg.Parameters.AddWithValue("id",(Guid)insert.Parameters["id"].Value!); leg.Parameters.AddWithValue("account",h.AccountA.Id);
            await leg.ExecuteNonQueryAsync();
            Assert.Equal("23514",(await Assert.ThrowsAsync<PostgresException>(()=>leg.ExecuteNonQueryAsync())).SqlState);
            await tx.RollbackAsync();
        }
        Assert.Equal(0m,await h.Balance(h.AccountA.Id)); Assert.Empty(await h.Records(h.Prefix)); await h.Reconcile();
    }

    [Fact]
    public async Task RuntimePrivilegesAndHistoricalForeignKeysRemainMinimal()
    {
        await using var connection=await TestDatabase.OpenVerifiedAsync();
        await using var command=new NpgsqlCommand("""
            SELECT NOT has_column_privilege(current_user,'yui."Accounts"','Balance','UPDATE')
             AND NOT has_table_privilege(current_user,'yui."Transactions"','DELETE')
             AND NOT has_column_privilege(current_user,'yui."Transactions"','SourceApplied','UPDATE')
             AND NOT has_column_privilege(current_user,'yui."Transactions"','OriginTransactionId','INSERT')
             AND NOT has_schema_privilege(current_user,'yui','CREATE')
             AND NOT pg_has_role(current_user,'yui_test_migration','MEMBER')
             AND has_function_privilege(current_user,'yui.apply_financial_leg(uuid,uuid)','EXECUTE')
             AND (SELECT count(*)=3 FROM pg_constraint WHERE conrelid='yui."Transactions"'::regclass AND contype='f' AND confdeltype='r')
             AND (SELECT count(*)=2 FROM pg_constraint WHERE conrelid='yui."Transactions"'::regclass AND contype='f' AND condeferrable AND condeferred)
             AND (SELECT proowner='yui_test_migration'::regrole FROM pg_proc WHERE oid='yui.apply_financial_leg(uuid,uuid)'::regprocedure)
            """,connection);
        Assert.Equal(true,await command.ExecuteScalarAsync());
    }

    private static NpgsqlCommand Insert(NpgsqlConnection connection,NpgsqlTransaction tx,Guid user,Guid account,string key)
    {
        var command=new NpgsqlCommand("""
            INSERT INTO yui."Transactions" ("Id","TransactionNumber","Type","TargetAccountId","Amount","Currency","RequesterId","IdempotencyKey","Fingerprint","CreatedAt")
            VALUES (@id,@number,@type,@account,@amount,@currency,@user,@key,@fingerprint,now())
            """,connection,tx);
        command.Parameters.AddWithValue("id",Guid.NewGuid()); command.Parameters.AddWithValue("number",Guid.NewGuid());
        command.Parameters.AddWithValue("type","Deposit"); command.Parameters.AddWithValue("account",account);
        command.Parameters.AddWithValue("amount",1m); command.Parameters.AddWithValue("currency","TRY"); command.Parameters.AddWithValue("user",user);
        command.Parameters.AddWithValue("key",key); command.Parameters.AddWithValue("fingerprint",new string('a',64)); return command;
    }
    private static async Task Rejected(NpgsqlConnection connection,string sql,Guid id,string state)
    {
        await using var tx=await connection.BeginTransactionAsync(); await using var command=new NpgsqlCommand(sql,connection,tx);
        command.Parameters.AddWithValue("id",id); Assert.Equal(state,(await Assert.ThrowsAsync<PostgresException>(()=>command.ExecuteNonQueryAsync())).SqlState);
        await tx.RollbackAsync();
    }
    private static async Task<NpgsqlConnection> OpenMigrationVerified()
    {
        // Fixed isolated allowlist, no environmental connection-string override, no cleanup.
        TestDatabase.Validate("127.0.0.1",5434,"yui_test","yui_test_runtime");
        var cs=new NpgsqlConnectionStringBuilder(TestDatabase.ConnectionString())
        {Username="yui_test_migration",Password=FinanceHarness.Secret("test-migration"),ApplicationName="YuiFinancialConstraintTests"};
        var connection=new NpgsqlConnection(cs.ConnectionString);
        try
        {
            await connection.OpenAsync();
            await using var guard=new NpgsqlCommand("SELECT current_database()='yui_test' AND current_user='yui_test_migration' AND marker='yui_test-foundation-v1' FROM yui_environment.identity WHERE database_name=current_database()",connection);
            if(await guard.ExecuteScalarAsync() is not true) throw new DatabaseIdentityMismatchException();
            return connection;
        }
        catch { await connection.DisposeAsync(); throw new DatabaseConnectionVerificationException(); }
    }
}
