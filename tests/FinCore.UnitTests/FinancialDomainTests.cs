using System.Security.Claims;
using FinCore.Application;
using FinCore.Domain;

namespace FinCore.UnitTests;

public sealed class FinancialDomainTests
{
    [Theory]
    [InlineData("40P01", true)][InlineData("40001", true)][InlineData("55P03", true)]
    [InlineData("57014", false)][InlineData("08006", false)][InlineData("23505", false)][InlineData("23514", false)]
    public void RetryClassificationIsAnExplicitAllowlist(string state, bool retry)
    {
        Assert.Equal(retry, FinancialRetry.IsRetryable(state)); Assert.Equal(3, FinancialRetry.MaximumAttempts);
    }
    [Theory]
    [InlineData("0", "invalid_amount")][InlineData("-0.01", "invalid_amount")]
    [InlineData("0.001", "excessive_precision")][InlineData("1.000", "excessive_precision")]
    [InlineData("1.00000000000000000000000000001", "excessive_precision")]
    [InlineData("9999999999999999.991", "excessive_precision")]
    [InlineData("10000000000000000", "amount_overflow")][InlineData("1e100", "amount_overflow")]
    [InlineData("1e-100", "excessive_precision")][InlineData("NaN", "invalid_amount")]
    public void RawMonetaryRejectionsAreExact(string value, string code)
        => Assert.Equal(code, Assert.Throws<FinancialValidationException>(() => Money.ParseExact(value)).Code);

    [Theory]
    [InlineData("0.01", "0.01")][InlineData("9999999999999999.99", "9999999999999999.99")]
    [InlineData("1e1", "10")][InlineData("1.20", "1.20")][InlineData("120e-2", "1.20")]
    public void MonetaryBoundariesAndExponentsRemainExact(string raw, string expected)
        => Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Money.ParseExact(raw));

    [Fact]
    public void BalanceCapacityRejectsOverflowAtTheCentBoundary()
    {
        Assert.True(Money.CanCredit(Money.Maximum - 0.01m, 0.01m));
        Assert.False(Money.CanCredit(Money.Maximum, 0.01m));
        Assert.Throws<FinancialValidationException>(() => Money.Validate(0.001m));
        Assert.Throws<FinancialValidationException>(() => Money.Validate(Money.Maximum + 0.01m));
    }

    [Fact]
    public void ShapesCurrencyAndSelfTransferCannotCreateACommand()
    {
        var a = Guid.NewGuid();
        Assert.Equal("self_transfer", Assert.Throws<FinancialValidationException>(() => new FinancialRequest(FinancialType.Transfer, a, a, 1, "TRY")).Code);
        Assert.Throws<FinancialValidationException>(() => new FinancialRequest(FinancialType.Deposit, a, a, 1, "TRY"));
        Assert.Throws<FinancialValidationException>(() => new FinancialRequest(FinancialType.Withdrawal, null, a, 1, "TRY"));
        Assert.Throws<FinancialValidationException>(() => new FinancialRequest((FinancialType)9, a, null, 1, "TRY"));
        Assert.Throws<FinancialValidationException>(() => new FinancialRequest(FinancialType.Deposit, null, a, 1, "USD"));
    }

    [Theory]
    [InlineData(null, FinancialStatus.Success, 200)][InlineData("insufficient_funds", FinancialStatus.Failed, 409)]
    public void RecordTransitionsOnlyOnce(string? code, FinancialStatus status, int http)
    {
        var record = new FinancialRecord(Guid.NewGuid(), "unit-key", new(FinancialType.Deposit, null, Guid.NewGuid(), 1, "TRY"));
        Assert.Equal(FinancialStatus.Pending, record.Status); Assert.Null(record.CompletedAt);
        record.Complete(code); Assert.Equal(status, record.Status); Assert.Equal(http, record.HttpStatus);
        Assert.NotNull(record.CompletedAt); Assert.NotEqual(Guid.Empty, record.TransactionNumber);
        Assert.Throws<InvalidOperationException>(() => record.Complete(null));
    }

    [Fact]
    public void FingerprintUsesCanonicalAmountAndAllSemanticFields()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var original = new FinancialRequest(FinancialType.Transfer, a, b, Money.ParseExact("1.0"), "TRY");
        Assert.Equal(original.Fingerprint, new FinancialRequest(FinancialType.Transfer, a, b, Money.ParseExact("1.00"), "TRY").Fingerprint);
        Assert.NotEqual(original.Fingerprint, new FinancialRequest(FinancialType.Transfer, b, a, 1, "TRY").Fingerprint);
        Assert.NotEqual(original.Fingerprint, new FinancialRequest(FinancialType.Transfer, a, b, 2, "TRY").Fingerprint);
        Assert.NotEqual(original.Fingerprint, new FinancialRequest(FinancialType.Deposit, null, b, 1, "TRY").Fingerprint);
    }

    [Theory]
    [InlineData("Customer", true)][InlineData("Admin", false)][InlineData("Customer,Admin", false)]
    [InlineData("Guest", false)][InlineData("", false)]
    public void FinancialPolicyRequiresAuthenticatedCustomerWithoutAdmin(string roles, bool expected)
    {
        var claims = roles.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(r => new Claim(ClaimTypes.Role, r));
        Assert.Equal(expected, FinancialAuthorization.CanInitiate(new(new ClaimsIdentity(claims, "unit"))));
        Assert.False(FinancialAuthorization.CanInitiate(new(new ClaimsIdentity(claims))));
    }
}
