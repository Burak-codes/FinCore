using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using FinCore.Application;
using FinCore.Domain;
using FinCore.Infrastructure.Identity;

namespace FinCore.Infrastructure.Database;

// Production registration is this inert implementation. Only the test assembly replaces it;
// there is no configuration/header/body switch that can enable fault injection.
public class FinancialObserver
{
    public virtual Task Observe(string phase, FinCoreDbContext db, FinancialRequest request, string key, int attempt, CancellationToken token) => Task.CompletedTask;
}

public sealed class FinancialEngine(IServiceScopeFactory scopes, FinancialSettings settings, FinancialObserver observer) : IFinance
{
    public async Task<FinancialResult> Execute(Guid requester, string key, FinancialRequest request, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= FinancialRetry.MaximumAttempts; attempt++)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FinCoreDbContext>();
            db.Database.SetCommandTimeout(settings.CommandTimeoutSeconds);
            if (db.Database.CreateExecutionStrategy().RetriesOnFailure) throw new InvalidOperationException("Provider retry must be disabled.");
            await using var transaction = await Begin(db, scope.ServiceProvider.GetRequiredService<LocalConfiguration>().EnvironmentName, cancellationToken);
            var committing = false;
            try
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('lock_timeout', {settings.LockTimeoutSeconds + "s"}, true), set_config('statement_timeout', {settings.CommandTimeoutSeconds + "s"}, true)", cancellationToken);
                await Authorize(db, requester, request, cancellationToken);
                await observer.Observe("before_reservation", db, request, key, attempt, cancellationToken);
                var candidate = new FinancialRecord(requester, key, request);
                var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO yui."Transactions" ("Id","TransactionNumber","Type","SourceAccountId","TargetAccountId","Amount","Currency","RequesterId","IdempotencyKey","Fingerprint","CreatedAt")
                    VALUES ({candidate.Id},{candidate.TransactionNumber},{request.Type.ToString()},{request.SourceAccountId}::uuid,{request.TargetAccountId}::uuid,{request.Amount},'TRY',{requester},{key},{request.Fingerprint},{candidate.CreatedAt})
                    ON CONFLICT ("RequesterId","IdempotencyKey") DO NOTHING
                    """, cancellationToken);
                var record = await db.Transactions.SingleAsync(x => x.RequesterId == requester && x.IdempotencyKey == key, cancellationToken);
                if (record.Fingerprint != request.Fingerprint) throw new ApplicationFailure(409, "idempotency_conflict");
                if (inserted == 0)
                {
                    if (record.Status == FinancialStatus.Pending) throw new ApplicationFailure(503, "commit_outcome_uncertain");
                    return FinancialResult.From(record);
                }
                await observer.Observe("reserved", db, request, key, attempt, cancellationToken);
                // PostgreSQL UUID ORDER BY is the shared ordering authority, including both transfer directions.
                var accounts = await db.Accounts.FromSqlInterpolated($"""
                    SELECT * FROM yui."Accounts"
                    WHERE "Id" = {request.SourceAccountId}::uuid OR "Id" = {request.TargetAccountId}::uuid
                    ORDER BY "Id" FOR UPDATE
                    """).AsNoTracking().ToListAsync(cancellationToken);
                await Authorize(db, requester, request, cancellationToken);
                await observer.Observe("locked", db, request, key, attempt, cancellationToken);
                var source = accounts.SingleOrDefault(x => x.Id == request.SourceAccountId);
                var target = accounts.SingleOrDefault(x => x.Id == request.TargetAccountId);
                if ((request.SourceAccountId.HasValue && source is null) || (request.TargetAccountId.HasValue && target is null))
                    throw new ApplicationFailure(404, "account_unavailable");
                var failure = accounts.Any(x => !x.IsActive) ? "account_inactive"
                    : source is not null && source.Balance < request.Amount ? "insufficient_funds"
                    : target is not null && !Money.CanCredit(target.Balance, request.Amount) ? "balance_overflow" : null;
                if (failure is null)
                {
                    if (source is not null)
                    {
                        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT yui.apply_financial_leg({record.Id},{source.Id})", cancellationToken);
                        await observer.Observe("after_debit", db, request, key, attempt, cancellationToken);
                    }
                    if (target is not null)
                    {
                        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT yui.apply_financial_leg({record.Id},{target.Id})", cancellationToken);
                        await observer.Observe("after_credit", db, request, key, attempt, cancellationToken);
                    }
                }
                record.Complete(failure);
                await db.SaveChangesAsync(cancellationToken);
                // Return the database's timestamp precision on both first response and replay.
                await db.Entry(record).ReloadAsync(cancellationToken);
                await observer.Observe("before_commit", db, request, key, attempt, cancellationToken);
                committing = true;
                // Finish the commit even if the HTTP caller disconnects; replay resolves response loss.
                await transaction.CommitAsync(CancellationToken.None);
                await observer.Observe("committed", db, request, key, attempt, CancellationToken.None);
                return FinancialResult.From(record);
            }
            catch (Exception error) when (Postgres(error) is { } pg && FinancialRetry.IsRetryable(pg.SqlState))
            {
                // A server rejection plus successful ROLLBACK is the only application retry path.
                try { await transaction.RollbackAsync(CancellationToken.None); }
                catch { throw new ApplicationFailure(503, "financial_temporarily_unavailable"); }
                if (attempt == FinancialRetry.MaximumAttempts) throw new ApplicationFailure(503, "financial_temporarily_unavailable");
            }
            catch (Exception error) when (committing && error is not PostgresException)
            {
                // Never retry an uncertain commit, even when a fresh SELECT finds no row.
                return await Resolve(requester, key, request);
            }
            catch (NpgsqlException) { throw new ApplicationFailure(503, "financial_temporarily_unavailable"); }
            catch (DbUpdateException error) when (error.InnerException is NpgsqlException) { throw new ApplicationFailure(503, "financial_temporarily_unavailable"); }
            catch (TimeoutException) { throw new ApplicationFailure(503, "financial_temporarily_unavailable"); }
        }
        throw new InvalidOperationException("Unreachable attempt boundary.");
    }

    private static PostgresException? Postgres(Exception error) => error as PostgresException ?? error.InnerException as PostgresException;

    private static async Task<IDbContextTransaction> Begin(FinCoreDbContext db, string environment, CancellationToken token)
    {
        try
        {
            await LocalDatabase.Verify(db, environment);
            return await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        }
        catch (NpgsqlException) { throw new ApplicationFailure(503, "financial_temporarily_unavailable"); }
        catch (TimeoutException) { throw new ApplicationFailure(503, "financial_temporarily_unavailable"); }
        catch (FinCoreDatabaseIdentityException) { throw new ApplicationFailure(503, "database_environment_mismatch"); }
    }

    private async Task<FinancialResult> Resolve(Guid requester, string key, FinancialRequest request)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FinCoreDbContext>();
            // Independent physical connection; do not reuse the uncertain session or its pool.
            db.Database.SetConnectionString(new NpgsqlConnectionStringBuilder(
                scope.ServiceProvider.GetRequiredService<LocalConfiguration>().RuntimeConnection) { Pooling = false }.ConnectionString);
            db.Database.SetCommandTimeout(settings.CommandTimeoutSeconds);
            await LocalDatabase.Verify(db, scope.ServiceProvider.GetRequiredService<LocalConfiguration>().EnvironmentName);
            await Authorize(db, requester, request, CancellationToken.None);
            await observer.Observe("verifying_commit", db, request, key, 0, CancellationToken.None);
            var record = await db.Transactions.AsNoTracking().SingleOrDefaultAsync(x => x.RequesterId == requester && x.IdempotencyKey == key);
            if (record is not null && record.Fingerprint == request.Fingerprint && record.Status != FinancialStatus.Pending)
                return FinancialResult.From(record);
        }
        catch (ApplicationFailure) { throw; }
        catch { /* Deliberately disclose neither connection diagnostics nor a false failure record. */ }
        throw new ApplicationFailure(503, "commit_outcome_uncertain");
    }

    private static async Task Authorize(FinCoreDbContext db, Guid requester, FinancialRequest request, CancellationToken token)
    {
        var roles = await (from membership in db.UserRoles join role in db.Roles on membership.RoleId equals role.Id
                           where membership.UserId == requester select role.Name).ToListAsync(token);
        if (!roles.Contains("Customer") || roles.Contains("Admin") ||
            !await db.Users.AnyAsync(x => x.Id == requester && (x.LockoutEnd == null || x.LockoutEnd <= DateTimeOffset.UtcNow), token))
            throw new ApplicationFailure(403, "financial_initiation_denied");
        if (!await db.Accounts.AnyAsync(a => a.Id == request.OwnedAccountId && db.Customers.Any(c => c.Id == a.CustomerId && c.UserId == requester), token) ||
            (request.Type == FinancialType.Transfer && !await db.Accounts.AnyAsync(a => a.Id == request.TargetAccountId, token)))
            throw new ApplicationFailure(404, "account_unavailable");
    }
}
