using System.Security.Claims;
using FinCore.Domain;

namespace FinCore.Application;

public static class FinancialAuthorization
{
    public static bool CanInitiate(ClaimsPrincipal user)
        => user.Identity?.IsAuthenticated == true && user.IsInRole("Customer") && !user.IsInRole("Admin");
}

public sealed record FinancialResult(Guid Id, Guid TransactionNumber, string Type, Guid? SourceAccountId,
    Guid? TargetAccountId, decimal Amount, string Currency, string Status, string? FailureCode,
    DateTime CreatedAt, DateTime CompletedAt, int HttpStatus)
{
    public static FinancialResult From(FinancialRecord record)
        => new(record.Id, record.TransactionNumber, record.Type.ToString(), record.SourceAccountId, record.TargetAccountId,
            record.Amount, record.Currency, record.Status.ToString(), record.FailureCode, record.CreatedAt,
            record.CompletedAt ?? throw new InvalidOperationException("Nonterminal result."), record.HttpStatus!.Value);
}

public interface IFinance
{
    Task<FinancialResult> Execute(Guid requester, string key, FinancialRequest request, CancellationToken cancellationToken);
}

public static class FinancialRetry
{
    public const int MaximumAttempts = 3;
    public static bool IsRetryable(string sqlState) => sqlState is "40P01" or "40001" or "55P03";
}

public sealed record FinancialSettings(int LockTimeoutSeconds = 5, int CommandTimeoutSeconds = 15, int RequestsPerMinute = 60)
{
    public void Validate()
    {
        if (LockTimeoutSeconds is < 1 or > 60 || CommandTimeoutSeconds <= LockTimeoutSeconds || CommandTimeoutSeconds > 120 || RequestsPerMinute is < 1 or > 10000)
            throw new InvalidOperationException("Invalid financial limits.");
    }
}
