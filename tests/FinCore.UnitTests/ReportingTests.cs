using System.Globalization;
using FinCore.Application;
using FinCore.Domain;

namespace FinCore.UnitTests;

public sealed class ReportingTests
{
    [Theory]
    [InlineData(0,20)][InlineData(-1,20)][InlineData(1,0)][InlineData(1,101)][InlineData(int.MaxValue,100)]
    public void PaginationRejectsInvalidOrOverflowingOffsets(int page,int size)
        => Assert.Equal("invalid_pagination",Assert.Throws<ApplicationFailure>(()=>new QueryPage(page,size).Offset).Code);

    [Fact]
    public void PaginationDefaultsAndSafeIntegerBoundaryAreExact()
    {
        Assert.Equal(new QueryPage(1,20),new QueryPage()); Assert.Equal(0,new QueryPage().Offset);
        Assert.Equal(100,new QueryPage(2,100).Offset); Assert.Equal(int.MaxValue-1,new QueryPage(int.MaxValue,1).Offset);
    }

    [Theory]
    [InlineData("79228162514264337593543950335.01")]
    [InlineData("79228162514264337593543950334.99")]
    [InlineData("1000000000000000000000000000.01")]
    [InlineData("NaN")][InlineData("Infinity")][InlineData("0.001")]
    public void AggregateConversionNeverRoundsOrTruncates(string value)
        => Assert.Equal("aggregate_overflow",Assert.Throws<ApplicationFailure>(()=>AggregateMoney.FromDatabase(value)).Code);

    [Theory]
    [InlineData("79228162514264337593543950335.00","79228162514264337593543950335")]
    [InlineData("19999999999999999.98","19999999999999999.98")]
    [InlineData("0.01","0.01")][InlineData("-0.01","-0.01")][InlineData("0","0")]
    public void AggregateConversionPreservesExactValuesBeyondAccountLimit(string raw,string expected)
        => Assert.Equal(decimal.Parse(expected,CultureInfo.InvariantCulture),AggregateMoney.FromDatabase(raw));

    [Theory]
    [InlineData("2024-02-29","2024-03-01",1,1,1)]
    [InlineData("2024-02-28","2024-03-02",3,1,2)]
    [InlineData("2023-12-31","2024-01-02",2,2,2)]
    [InlineData("2024-01-01","2025-01-01",366,53,12)]
    [InlineData("2024-01-07","2025-01-07",366,54,13)]
    public void IstanbulCalendarBucketsRespectLeapWeekMonthAndYearBoundaries(string start,string end,int days,int weeks,int months)
    {
        var range=ReportRange.Parse(start,end,DateTimeOffset.UnixEpoch);
        Assert.Equal(days,range.Buckets("daily").Count()); Assert.Equal(weeks,range.Buckets("weekly").Count()); Assert.Equal(months,range.Buckets("monthly").Count());
        Assert.All(range.Buckets("weekly"),d=>Assert.Equal(DayOfWeek.Monday,d.DayOfWeek));
        Assert.Equal(DateTimeKind.Utc,range.StartUtc.Kind);
        Assert.Equal(range.StartDate.ToDateTime(TimeOnly.MinValue).AddHours(-3),DateTime.SpecifyKind(range.StartUtc,DateTimeKind.Unspecified));
    }

    [Fact]
    public void DefaultReportWindowUsesIstanbulTodayRegardlessOfServerZone()
    {
        var now=new DateTimeOffset(2024,3,1,21,30,0,TimeSpan.Zero);
        var range=ReportRange.Parse(null,null,now);
        Assert.Equal(new DateOnly(2024,2,2),range.StartDate); Assert.Equal(new DateOnly(2024,3,3),range.EndDate);
        Assert.Equal(30,range.Buckets("daily").Count());
        Assert.Equal(TimeSpan.FromHours(3),ReportRange.Istanbul.GetUtcOffset(now));
    }

    [Theory]
    [InlineData("2023-02-29","2023-03-01")][InlineData("2024-03-01","2024-03-01")]
    [InlineData("2024-03-02","2024-03-01")][InlineData("2024-01-01","2025-01-02")]
    [InlineData("2024-01-01",null)][InlineData("2024-01-01T00:00:00Z","2024-01-02")]
    public void ReportRangeRejectsInvalidIncompleteOrUnboundedDates(string start,string? end)
        => Assert.Equal("invalid_report_range",Assert.Throws<ApplicationFailure>(()=>ReportRange.Parse(start,end,DateTimeOffset.UnixEpoch)).Code);

    [Fact]
    public void HistoryFiltersCombineExactBoundsAndNormalizeOffsetWithoutRoundingMoney()
    {
        var filter=HistoryFilter.Parse("2024-03-01T00:00:00+03:00","2024-03-02T00:00:00+03:00","Transfer","0","9999999999999999.99","amount","asc",2,100);
        Assert.Equal(new DateTime(2024,2,29,21,0,0,DateTimeKind.Utc),filter.Start);
        Assert.Equal(FinancialType.Transfer,filter.Type); Assert.Equal(0m,filter.Minimum); Assert.Equal(Money.Maximum,filter.Maximum);
        Assert.Equal(100,filter.Page.Offset); Assert.False(filter.Descending);
        var submicro=HistoryFilter.Parse("2024-01-01T00:00:00.0000001Z","2024-01-01T00:00:00.0000009Z",null,null,null);
        Assert.Equal(submicro.Start,submicro.End); Assert.Equal(10,submicro.Start!.Value.Ticks%TimeSpan.TicksPerSecond);
    }

    [Theory]
    [InlineData("date")][InlineData("range")][InlineData("type")][InlineData("amount")][InlineData("bounds")][InlineData("sort")][InlineData("direction")]
    public void UnsupportedHistoryFiltersAreRejected(string mode)
    {
        Assert.Throws<ApplicationFailure>(()=>HistoryFilter.Parse(mode=="date" ? "2024-01-01" : "2024-01-01T00:00:00Z",
            mode=="range" ? "2023-01-01T00:00:00Z" : null,mode=="type" ? "9" : null,
            mode=="amount" ? "1.00000000000000000000000000001" : mode=="bounds" ? "2" : null,
            mode=="bounds" ? "1" : null,mode=="sort" ? "amount;drop table" : "completedAt",mode=="direction" ? "DESC --" : "desc"));
    }
}
