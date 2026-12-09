using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using FinCore.Domain;

namespace FinCore.Application;

public sealed record QueryPage(int PageNumber = 1, int PageSize = 20)
{
    public int Offset
    {
        get
        {
            if (PageNumber < 1 || PageSize is < 1 or > 100) throw new ApplicationFailure(400, "invalid_pagination");
            var offset = ((long)PageNumber - 1) * PageSize;
            if (offset > int.MaxValue) throw new ApplicationFailure(400, "invalid_pagination");
            return (int)offset;
        }
    }
}

public sealed record HistoryFilter(DateTime? Start, DateTime? End, FinancialType? Type, decimal? Minimum,
    decimal? Maximum, string Sort, bool Descending, QueryPage Page)
{
    public static HistoryFilter Parse(string? start, string? end, string? type, string? minAmount,
        string? maxAmount, string sort = "completedAt", string direction = "desc", int page = 1, int pageSize = 20)
    {
        var from = Instant(start); var to = Instant(end);
        if (from.HasValue && to.HasValue && from >= to) throw new ApplicationFailure(400, "invalid_date_range");
        FinancialType? kind = type switch
        {
            null => null, "Deposit" => FinancialType.Deposit, "Withdrawal" => FinancialType.Withdrawal,
            "Transfer" => FinancialType.Transfer, _ => throw new ApplicationFailure(400, "invalid_transaction_type")
        };
        decimal? MoneyFilter(string? value)
        {
            if (value is null) return null;
            if (value is "0" or "0.0" or "0.00") return 0;
            try { return Money.ParseExact(value); }
            catch (FinancialValidationException) { throw new ApplicationFailure(400, "invalid_amount_filter"); }
        }
        var minimum = MoneyFilter(minAmount); var maximum = MoneyFilter(maxAmount);
        if (minimum.HasValue && maximum.HasValue && minimum > maximum) throw new ApplicationFailure(400, "invalid_amount_range");
        if (sort is not ("completedAt" or "amount" or "type")) throw new ApplicationFailure(400, "invalid_sort");
        if (direction is not ("asc" or "desc")) throw new ApplicationFailure(400, "invalid_sort");
        var paging = new QueryPage(page, pageSize); _ = paging.Offset;
        return new(MicrosecondCeiling(from), MicrosecondCeiling(to), kind, minimum, maximum, sort, direction == "desc", paging);
    }

    private static DateTime? MicrosecondCeiling(DateTime? value)
    {
        if (!value.HasValue || value.Value.Ticks % 10 == 0) return value;
        var delta = 10 - value.Value.Ticks % 10;
        if (value.Value.Ticks > DateTime.MaxValue.Ticks - delta) throw new ApplicationFailure(400, "invalid_date");
        return new DateTime(value.Value.Ticks + delta, DateTimeKind.Utc);
    }

    private static DateTime? Instant(string? value)
    {
        if (value is null) return null;
        // Require an explicit offset; never interpret a date using the server's local zone.
        if (value.Length > 40 || !Regex.IsMatch(value, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant) ||
            !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            throw new ApplicationFailure(400, "invalid_date");
        return parsed.UtcDateTime;
    }
}

public sealed record ReportRange(DateOnly StartDate, DateOnly EndDate, DateTime StartUtc, DateTime EndUtc)
{
    public const int MaximumDays = 366;
    public static TimeZoneInfo Istanbul { get; } = FindIstanbul();
    private static TimeZoneInfo FindIstanbul()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("Turkey Standard Time"); }
    }
    public static ReportRange Parse(string? start, string? end, DateTimeOffset now)
    {
        DateOnly from; DateOnly to;
        if (start is null && end is null)
        {
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Istanbul).DateTime);
            from = today.AddDays(-29); to = today.AddDays(1);
        }
        else if (!DateOnly.TryParseExact(start, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out from) ||
                 !DateOnly.TryParseExact(end, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out to))
            throw new ApplicationFailure(400, "invalid_report_range");
        if (from >= to || to.DayNumber - from.DayNumber > MaximumDays || from.Year < 2 || to.Year > 9998)
            throw new ApplicationFailure(400, "invalid_report_range");
        return new(from, to, Utc(from), Utc(to));
    }
    public static DateTime Utc(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        if (Istanbul.IsInvalidTime(local) || Istanbul.IsAmbiguousTime(local)) throw new ApplicationFailure(400, "invalid_report_range");
        return TimeZoneInfo.ConvertTimeToUtc(local, Istanbul);
    }
    public IEnumerable<DateOnly> Buckets(string period)
    {
        var current = period switch
        {
            "daily" => StartDate,
            "weekly" => StartDate.AddDays(-(((int)StartDate.DayOfWeek + 6) % 7)),
            "monthly" => new DateOnly(StartDate.Year, StartDate.Month, 1),
            _ => throw new ApplicationFailure(400, "invalid_report_period")
        };
        var count = 0; var maximum = period == "daily" ? 366 : period == "weekly" ? 54 : 13;
        while (current < EndDate)
        {
            if (++count > maximum) throw new ApplicationFailure(400, "invalid_report_range");
            yield return current;
            current = period switch { "daily" => current.AddDays(1), "weekly" => current.AddDays(7), _ => current.AddMonths(1) };
        }
    }
}

public static class AggregateMoney
{
    // PostgreSQL SUM(numeric) is unbounded by numeric(18,2). Construct decimal only
    // when the exact coefficient fits its 96-bit representation; TryParse can round.
    public static decimal FromDatabase(string raw)
    {
        if (raw.Length > 128 || !Regex.IsMatch(raw, @"^-?\d+(?:\.\d{1,2})?$", RegexOptions.CultureInvariant))
            throw new ApplicationFailure(422, "aggregate_overflow");
        var negative = raw.StartsWith('-'); var parts = raw.TrimStart('-').Split('.');
        var scale = parts.Length == 2 ? parts[1].Length : 0;
        var coefficient = BigInteger.Parse(string.Concat(parts), CultureInfo.InvariantCulture);
        var maximum = new BigInteger(decimal.MaxValue);
        while (coefficient > maximum && scale > 0 && coefficient % 10 == 0) { coefficient /= 10; scale--; }
        if (coefficient > maximum) throw new ApplicationFailure(422, "aggregate_overflow");
        return new decimal(unchecked((int)(uint)(coefficient & uint.MaxValue)), unchecked((int)(uint)((coefficient >> 32) & uint.MaxValue)),
            unchecked((int)(uint)(coefficient >> 64)), negative, (byte)scale);
    }
}

public sealed record HistoryItem(Guid Id, Guid TransactionNumber, string Type, Guid? SourceAccountId,
    Guid? TargetAccountId, decimal Amount, string Currency, string Status, string? FailureCode,
    DateTime CreatedAt, DateTime CompletedAt);
public sealed record HistoryPage(IReadOnlyList<HistoryItem> Items, int PageNumber, int PageSize, long Total);
public sealed record ReportTotals(decimal Inflow, decimal Outflow, decimal InternalTransferVolume, long SuccessCount, long FailedCount);
public sealed record SummaryReport(DateOnly StartDate, DateOnly EndDate, string Timezone, ReportTotals Totals);
public sealed record PeriodReport(DateOnly PeriodStart, ReportTotals Totals);
public sealed record GroupedReport(DateOnly StartDate, DateOnly EndDate, string Timezone, string Period, IReadOnlyList<PeriodReport> Items);
public sealed record ReconciledAccount(Guid AccountId, decimal ActualBalance, decimal ExpectedBalance, decimal Difference, bool Matches);
public sealed record ReconciliationReport(DateTime SnapshotAt, int PageNumber, int PageSize, long TotalAccounts,
    long MismatchedAccounts, decimal TotalActualBalance, decimal TotalExpectedBalance, decimal Difference,
    bool Matches, IReadOnlyList<ReconciledAccount> Items);

public interface IReporting
{
    Task<HistoryPage> History(Guid account, Guid requester, bool admin, HistoryFilter filter, CancellationToken token);
    Task<HistoryItem> Detail(Guid id, Guid requester, bool admin, CancellationToken token);
    Task<SummaryReport> Summary(Guid? account, Guid requester, bool admin, ReportRange range, CancellationToken token);
    Task<GroupedReport> Grouped(string period, Guid requester, ReportRange range, CancellationToken token);
    Task<ReconciliationReport> Reconcile(Guid? account, Guid requester, QueryPage page, CancellationToken token);
}
