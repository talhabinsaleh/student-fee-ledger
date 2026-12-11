using FeeLedger.Api.Domain;

namespace FeeLedger.Tests.Unit;

public class FeeCalculatorTests
{
    [Theory]
    // totalFee, percent, expected discount
    [InlineData(new long[] { 500 }, "17.5", 88)]          // 87.5 → 88 (the example in the brief: .5 goes up)
    [InlineData(new long[] { 500 }, "17.3", 87)]          // 86.5 → 87
    [InlineData(new long[] { 500 }, "17.1", 86)]          // 85.5 → 86
    [InlineData(new long[] { 999 }, "10", 100)]           // 99.9 → 100
    [InlineData(new long[] { 1001 }, "10", 100)]          // 100.1 → 100
    [InlineData(new long[] { 10000, 12000, 8000 }, "15", 4500)]
    [InlineData(new long[] { 12345 }, "0", 0)]
    [InlineData(new long[] { 12345 }, "100", 12345)]
    [InlineData(new long[] { 3 }, "50", 2)]               // 1.5 → 2
    [InlineData(new long[] { 1 }, "50", 1)]               // 0.5 → 1
    [InlineData(new long[] { 1 }, "49.99", 0)]            // 0.4999 → 0
    [InlineData(new long[] { 100 }, "0.29", 0)]           // 0.29 (classic float trap) → 0
    [InlineData(new long[] { 250 }, "0.2", 1)]            // 0.5 → 1
    public void Discount_is_rounded_half_up_on_the_total(long[] fees, string percent, long expected)
    {
        var r = FeeCalculator.Calculate(fees, decimal.Parse(percent, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(fees.Sum(), r.TotalFee);
        Assert.Equal(expected, r.DiscountAmount);
        Assert.Equal(r.TotalFee - r.DiscountAmount, r.TotalPayable);
    }

    [Fact]
    public void Discount_is_computed_on_the_total_not_per_course()
    {
        // Per course: 0.5 + 0.5 + 0.5 would round to 1+1+1 = 3. On the total: 1.5 → 2.
        var r = FeeCalculator.Calculate(new long[] { 1, 1, 1 }, 50m);
        Assert.Equal(2, r.DiscountAmount);
        Assert.Equal(1, r.TotalPayable);
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("100.01")]
    public void Discount_outside_0_to_100_is_rejected(string percent) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => FeeCalculator.Calculate(new long[] { 100 }, decimal.Parse(percent, System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData("15", true)]
    [InlineData("15.5", true)]
    [InlineData("15.55", true)]
    [InlineData("15.555", false)]
    [InlineData("0.001", false)]
    public void At_most_two_decimals(string value, bool ok) =>
        Assert.Equal(ok, FeeCalculator.HasAtMostTwoDecimals(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture)));
}

public class ReceiptNumberTests
{
    [Theory]
    [InlineData(101, 1, "1010000001")]
    [InlineData(101, 42, "1010000042")]
    [InlineData(250, 9_999_999, "2509999999")]
    [InlineData(999, 1234567, "9991234567")]
    public void Format_is_10_digits_branch_code_first(int code, long seq, string expected)
    {
        var receipt = ReceiptNumber.Format(code, seq);
        Assert.Equal(expected, receipt);
        Assert.Equal(10, receipt.Length);
        Assert.Equal((code, seq), ReceiptNumber.Parse(receipt));
    }

    [Theory]
    [InlineData(100, 1)]
    [InlineData(1000, 1)]
    [InlineData(101, 0)]
    [InlineData(101, 10_000_000)]
    public void Out_of_range_is_rejected(int code, long seq) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ReceiptNumber.Format(code, seq));
}

public class DhakaTimeTests
{
    [Fact]
    public void Dhaka_day_is_utc_plus_6()
    {
        var (start, end) = DhakaTime.DayRangeUtc(new DateOnly(2026, 12, 12));
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 18, 0, 0, TimeSpan.Zero), start);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 18, 0, 0, TimeSpan.Zero), end);
    }

    [Theory]
    [InlineData("2026-12-11T17:59:59Z", "2026-12-11")] // 23:59:59 in Dhaka
    [InlineData("2026-12-11T18:00:00Z", "2026-12-12")] // midnight in Dhaka
    [InlineData("2026-12-12T00:30:00+06:00", "2026-12-12")]
    public void DateOf_uses_Dhaka_calendar(string instant, string expectedDay) =>
        Assert.Equal(DateOnly.Parse(expectedDay), DhakaTime.DateOf(DateTimeOffset.Parse(instant)));

    [Theory]
    [InlineData("2026-12-12T10:30", "2026-12-12T04:30:00Z")]          // no offset → Dhaka wall clock
    [InlineData("2026-12-12T10:30:00", "2026-12-12T04:30:00Z")]
    [InlineData("2026-12-12T10:30:00+06:00", "2026-12-12T04:30:00Z")]
    [InlineData("2026-12-12T04:30:00Z", "2026-12-12T04:30:00Z")]
    [InlineData("2026-12-12T00:30:00-05:00", "2026-12-12T05:30:00Z")]
    public void Parses_instants_and_treats_offsetless_as_Dhaka(string text, string expectedUtc)
    {
        Assert.True(DhakaTime.TryParseInstant(text, out var utc));
        Assert.Equal(DateTimeOffset.Parse(expectedUtc), utc);
    }

    [Theory]
    [InlineData("")]
    [InlineData("yesterday")]
    [InlineData("2026-13-40T10:00")]
    public void Rejects_garbage(string text) => Assert.False(DhakaTime.TryParseInstant(text, out _));
}

public class MobileTests
{
    [Theory]
    [InlineData("01712345678", "01712345678")]
    [InlineData("+8801712345678", "01712345678")]
    [InlineData("8801712345678", "01712345678")]
    [InlineData("01712-345678", "01712345678")]
    [InlineData("017 1234 5678", "01712345678")]
    [InlineData("০১৭১২৩৪৫৬৭৮", "01712345678")]
    [InlineData("01312345678", "01312345678")]
    public void Normalizes_valid_numbers(string input, string expected) => Assert.Equal(expected, Mobile.Normalize(input));

    [Theory]
    [InlineData("")]
    [InlineData("0171234567")]   // 10 digits
    [InlineData("017123456789")] // 12 digits
    [InlineData("01212345678")]  // 012 is not a mobile prefix
    [InlineData("02912345678")]
    [InlineData("0171234567a")]
    public void Rejects_invalid_numbers(string input) => Assert.Null(Mobile.Normalize(input));
}

public class DiscountSplitTests
{
    [Theory]
    [InlineData(new long[] { 101, 101, 101 }, 152, new long[] { 51, 51, 50 })]       // per-course rounding would give 153
    [InlineData(new long[] { 300, 200 }, 88, new long[] { 53, 35 })]                 // 52.8 / 35.2 → the leftover goes to 52.8
    [InlineData(new long[] { 12000, 15000, 8000 }, 5250, new long[] { 1800, 2250, 1200 })]
    [InlineData(new long[] { 5000, 0 }, 500, new long[] { 500, 0 })]                 // free course gets no discount
    [InlineData(new long[] { 1000 }, 0, new long[] { 0 })]
    [InlineData(new long[] { 0, 0 }, 0, new long[] { 0, 0 })]
    public void Shares_add_up_to_the_total(long[] fees, long total, long[] expected)
    {
        var parts = FeeLedger.Api.Domain.FeeCalculator.SplitDiscount(fees, total);
        Assert.Equal(expected, parts);
        Assert.Equal(total, parts.Sum());
    }

    [Fact]
    public void Random_cases_always_sum_exactly_and_never_exceed_a_fee()
    {
        var rnd = new Random(42);
        for (var n = 0; n < 2000; n++)
        {
            var fees = Enumerable.Range(0, rnd.Next(1, 6)).Select(_ => (long)rnd.Next(0, 50_000)).ToArray();
            var pct = Math.Round((decimal)rnd.NextDouble() * 100, 2);
            var total = FeeLedger.Api.Domain.FeeCalculator.Calculate(fees, pct).DiscountAmount;
            var parts = FeeLedger.Api.Domain.FeeCalculator.SplitDiscount(fees, total);
            Assert.Equal(total, parts.Sum());
            Assert.All(fees.Zip(parts), x => Assert.InRange(x.Second, 0, x.First));
        }
    }
}
