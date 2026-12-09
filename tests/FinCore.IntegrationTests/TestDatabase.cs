using Npgsql;

namespace FinCore.IntegrationTests;

internal static class TestDatabase
{
    internal static void Validate(string host, int port, string database, string user)
    {
        if (host != "127.0.0.1" || port != 5434 || database != "yui_test" || user != "yui_test_runtime")
            throw new InvalidOperationException("Refusing non-YUI-test database target.");
    }

    internal static string ConnectionString()
    {
        // No arbitrary connection string/env override: reject before reading any credential or connecting.
        Validate("127.0.0.1", 5434, "yui_test", "yui_test_runtime");
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "FinCore.slnx"))) root = root.Parent;
        if (root is null) throw new InvalidOperationException("FinCore project root not found.");
        var password = File.ReadAllText(Path.Combine(root.FullName, ".local", "secrets", "test-runtime")).Trim();
        if (password.Length < 32) throw new InvalidOperationException("Dedicated test secret missing or invalid.");
        return new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = 5434, Database = "yui_test", Username = "yui_test_runtime",
            Password = password, IncludeErrorDetail = false, Timeout = 5, CommandTimeout = 5,
            ApplicationName = "YuiIntegrationTests"
        }.ConnectionString;
    }

    internal static async Task<NpgsqlConnection> OpenVerifiedAsync(string expectedMarker = "yui_test-foundation-v1", CancellationToken cancellationToken = default)
    {
        var connection = new NpgsqlConnection(ConnectionString());
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("SELECT current_database() = 'yui_test' AND current_user = 'yui_test_runtime' AND marker = @marker FROM yui_environment.identity WHERE database_name = current_database()", connection);
            command.Parameters.AddWithValue("marker", expectedMarker);
            if (await command.ExecuteScalarAsync() is not true)
                throw new DatabaseIdentityMismatchException();
            return connection;
        }
        catch (DatabaseIdentityMismatchException)
        {
            await connection.DisposeAsync();
            throw;
        }
        catch
        {
            await connection.DisposeAsync();
            // Never include connection strings or authentication diagnostics in test output.
            throw new DatabaseConnectionVerificationException();
        }
    }
}
