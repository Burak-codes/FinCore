using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FinCore.Domain;

public sealed class FinancialValidationException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

public static partial class Money
{
    public const decimal Maximum = 9999999999999999.99m;

    // Inspect the original JSON token before any decimal conversion can round it.
    public static decimal ParseExact(string raw)
    {
        if (raw.Length > 128) throw new FinancialValidationException("invalid_amount");
        var match = Number().Match(raw);
        if (!match.Success) throw new FinancialValidationException("invalid_amount");
        var digits = BigInteger.Parse(match.Groups["whole"].Value + match.Groups["fraction"].Value, CultureInfo.InvariantCulture);
        if (match.Groups["negative"].Success || digits == 0) throw new FinancialValidationException("invalid_amount");
        if (!int.TryParse(match.Groups["exponent"].Success ? match.Groups["exponent"].Value : "0", CultureInfo.InvariantCulture, out var exponent))
            throw new FinancialValidationException("invalid_amount");
        var scale = (long)match.Groups["fraction"].Length - exponent;
        if (scale > 2) throw new FinancialValidationException("excessive_precision");
        if (scale < -18) throw new FinancialValidationException("amount_overflow");
        var cents = digits * BigInteger.Pow(10, (int)(2 - scale));
        if (cents > new BigInteger(999999999999999999L)) throw new FinancialValidationException("amount_overflow");
        return (decimal)cents / 100m;
    }

    public static void Validate(decimal amount)
    {
        if (amount <= 0) throw new FinancialValidationException("invalid_amount");
        if (amount > Maximum) throw new FinancialValidationException("amount_overflow");
        if (amount * 100m != decimal.Truncate(amount * 100m)) throw new FinancialValidationException("excessive_precision");
    }

    public static bool CanCredit(decimal balance, decimal amount) => balance >= 0 && balance <= Maximum - amount;

    [GeneratedRegex(@"^(?<negative>-)?(?<whole>0|[1-9][0-9]*)(?:\.(?<fraction>[0-9]+))?(?:[eE](?<exponent>[+-]?[0-9]+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex Number();
}

public enum FinancialType { Deposit, Withdrawal, Transfer }
public enum FinancialStatus { Pending, Success, Failed }

public sealed record FinancialRequest
{
    public FinancialType Type { get; }
    public Guid? SourceAccountId { get; }
    public Guid? TargetAccountId { get; }
    public decimal Amount { get; }
    public string Currency { get; }
    public Guid OwnedAccountId => (Type == FinancialType.Deposit ? TargetAccountId : SourceAccountId)!.Value;
    public string Fingerprint { get; }

    public FinancialRequest(FinancialType type, Guid? source, Guid? target, decimal amount, string currency)
    {
        Money.Validate(amount);
        if (currency != "TRY") throw new FinancialValidationException("invalid_currency");
        if (!Enum.IsDefined(type) || source == Guid.Empty || target == Guid.Empty ||
            (type == FinancialType.Deposit && (source is not null || target is null)) ||
            (type == FinancialType.Withdrawal && (source is null || target is not null)) ||
            (type == FinancialType.Transfer && (source is null || target is null)))
            throw new FinancialValidationException("invalid_account_reference");
        if (source is not null && source == target) throw new FinancialValidationException("self_transfer");
        Type = type; SourceAccountId = source; TargetAccountId = target; Amount = amount; Currency = currency;
        var canonical = $"v1|{type}|{source?.ToString("D") ?? "-"}|{target?.ToString("D") ?? "-"}|{amount.ToString("0.00", CultureInfo.InvariantCulture)}|TRY";
        Fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}

public sealed class FinancialRecord
{
    public Guid Id { get; private set; }
    public Guid TransactionNumber { get; private set; }
    public FinancialType Type { get; private set; }
    public Guid? SourceAccountId { get; private set; }
    public Guid? TargetAccountId { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "TRY";
    public Guid RequesterId { get; private set; }
    public string IdempotencyKey { get; private set; } = "";
    public string Fingerprint { get; private set; } = "";
    public FinancialStatus Status { get; private set; }
    public string? FailureCode { get; private set; }
    public int? HttpStatus { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public bool SourceApplied { get; private set; }
    public bool TargetApplied { get; private set; }
    private FinancialRecord() { }

    public FinancialRecord(Guid requester, string key, FinancialRequest request)
    {
        if (requester == Guid.Empty || string.IsNullOrEmpty(key) || key.Length > 128) throw new ArgumentException("Invalid reservation.");
        Id = Guid.NewGuid(); TransactionNumber = Guid.NewGuid(); RequesterId = requester; IdempotencyKey = key;
        Type = request.Type; SourceAccountId = request.SourceAccountId; TargetAccountId = request.TargetAccountId;
        Amount = request.Amount; Currency = request.Currency; Fingerprint = request.Fingerprint;
        CreatedAt = DateTime.UtcNow;
    }

    public void Complete(string? failureCode)
    {
        if (Status != FinancialStatus.Pending) throw new InvalidOperationException("Terminal financial record is immutable.");
        if (failureCode is not null && failureCode is not ("insufficient_funds" or "account_inactive" or "balance_overflow"))
            throw new ArgumentException("Unsupported business failure.");
        Status = failureCode is null ? FinancialStatus.Success : FinancialStatus.Failed;
        FailureCode = failureCode; HttpStatus = failureCode is null ? 200 : 409; CompletedAt = DateTime.UtcNow;
    }
}
