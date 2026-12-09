using Npgsql;
using FinCore.Infrastructure.Identity;

namespace FinCore.Infrastructure.Database;

public class DatabaseReadiness(LocalConfiguration config)
{
    protected virtual string ConnectionString => new NpgsqlConnectionStringBuilder(config.RuntimeConnection)
        { Timeout = 2, CommandTimeout = 2, Pooling = false }.ConnectionString;
    protected virtual string ExpectedEnvironment => config.EnvironmentName;
    protected virtual string RequiredRelation => "yui.\"Transactions\"";
    protected virtual Task Open(NpgsqlConnection connection, CancellationToken token) => connection.OpenAsync(token);
    public async Task<bool> Check(CancellationToken token)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token); bounded.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await using var connection = new NpgsqlConnection(ConnectionString); await Open(connection, bounded.Token);
            await using (var schema = new NpgsqlCommand("SELECT \"Id\",\"Type\",\"Status\",\"SourceAccountId\",\"TargetAccountId\",\"Amount\",\"CompletedAt\" FROM yui.\"Transactions\" LIMIT 0", connection))
                await schema.ExecuteNonQueryAsync(bounded.Token);
            await using var command = new NpgsqlCommand("""
                SELECT current_database()=@db AND current_user=@role AND marker=@marker
                  AND has_schema_privilege(current_user,'yui','USAGE') AND to_regclass(@relation) IS NOT NULL
                  AND has_table_privilege(current_user,'yui."Accounts"','SELECT')
                  AND has_table_privilege(current_user,'yui."Customers"','SELECT')
                  AND has_table_privilege(current_user,'yui."AspNetUsers"','SELECT')
                  AND has_table_privilege(current_user,'yui."Transactions"','SELECT')
                  AND has_column_privilege(current_user,'yui."Transactions"','Status','UPDATE')
                  AND has_column_privilege(current_user,'yui."Transactions"','Amount','INSERT')
                  AND has_function_privilege(current_user,'yui.apply_financial_leg(uuid,uuid)','EXECUTE')
                  AND NOT has_column_privilege(current_user,'yui."Accounts"','Balance','UPDATE')
                FROM yui_environment.identity WHERE database_name=current_database()
                """, connection);
            command.Parameters.AddWithValue("db", "yui_" + ExpectedEnvironment);
            command.Parameters.AddWithValue("role", "yui_" + ExpectedEnvironment + "_runtime");
            command.Parameters.AddWithValue("marker", "yui_" + ExpectedEnvironment + "-foundation-v1");
            command.Parameters.AddWithValue("relation", RequiredRelation);
            return await command.ExecuteScalarAsync(bounded.Token) is true;
        }
        catch { return false; }
    }
}
