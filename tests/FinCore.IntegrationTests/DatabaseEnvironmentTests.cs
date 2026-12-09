using Microsoft.EntityFrameworkCore;
using Npgsql;
using FinCore.Infrastructure.Database;

namespace FinCore.IntegrationTests;

[Trait("Category", "Database")]
public sealed class DatabaseEnvironmentTests
{
    [Fact]
    public async Task ConnectionCancellationCannotSatisfyMarkerMismatchAssertion()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<DatabaseConnectionVerificationException>(
            () => TestDatabase.OpenVerifiedAsync("wrong-marker", cancellation.Token));
    }

    [Fact]
    public async Task WrongDatabaseMarkerRejectedWithoutWrites()
        => await Assert.ThrowsAsync<DatabaseIdentityMismatchException>(() => TestDatabase.OpenVerifiedAsync("wrong-marker"));

    [Theory]
    [InlineData("127.0.0.1", 5433, "yui_dev", "yui_dev_runtime")]
    [InlineData("127.0.0.1", 5432, "yui_test", "yui_test_runtime")]
    [InlineData("localhost", 5434, "yui_test", "yui_test_runtime")]
    [InlineData("127.0.0.1", 5434, "other_test", "yui_test_runtime")]
    [InlineData("127.0.0.1", 5434, "yui_test", "yui_test_migration")]
    public void WrongTargetRejectedBeforeConnection(string host, int port, string database, string user)
        => Assert.Throws<InvalidOperationException>(() => TestDatabase.Validate(host, port, database, user));

    [Fact]
    public async Task RuntimeConnectsToMarkedPostgres18_ThroughEfCore()
    {
        await using var connection = await TestDatabase.OpenVerifiedAsync();
        Assert.Equal(18, connection.PostgreSqlVersion.Major);
        var options = new DbContextOptionsBuilder<FinCoreDbContext>().UseNpgsql(connection).Options;
        await using var context = new FinCoreDbContext(options);
        Assert.True(await context.Database.CanConnectAsync());
        Assert.Equal(1, await context.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\"").SingleAsync());
    }

    [Fact]
    public async Task RuntimeIsUnprivileged_AndCannotCreateSchemaOrRoleOrModifyMarker()
    {
        await using var connection = await TestDatabase.OpenVerifiedAsync();
        await using var flags = new NpgsqlCommand("SELECT NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolreplication AND NOT rolbypassrls FROM pg_roles WHERE rolname=current_user", connection);
        Assert.Equal(true, await flags.ExecuteScalarAsync());
        foreach (var sql in new[] { "CREATE SCHEMA forbidden", "CREATE ROLE forbidden", "CREATE TABLE yui.forbidden (id int)", "CREATE TABLE public.forbidden (id int)", "UPDATE yui_environment.identity SET marker=marker" })
        {
            await using var transaction = await connection.BeginTransactionAsync();
            try
            {
                await using var command = new NpgsqlCommand(sql, connection, transaction);
                var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
            }
            finally { await transaction.RollbackAsync(); }
        }
    }
}
