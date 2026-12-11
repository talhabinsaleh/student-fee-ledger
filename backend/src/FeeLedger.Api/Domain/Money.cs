namespace FeeLedger.Api.Domain;

public record FeeBreakdown(long TotalFee, long DiscountAmount, long TotalPayable);

public static class FeeCalculator
{
    /// <summary>
    /// discount = round(totalFee × discountPercent ÷ 100) to whole taka, with an exact .5 going up (87.5 → 88).
    /// Done in decimal, so there is no binary floating-point error (e.g. 0.29 × 100 stays exact).
    /// </summary>
    public static FeeBreakdown Calculate(IEnumerable<long> courseFees, decimal discountPercent)
    {
        if (discountPercent < 0 || discountPercent > 100)
            throw new ArgumentOutOfRangeException(nameof(discountPercent), "Must be between 0 and 100.");

        long totalFee = 0;
        foreach (var fee in courseFees)
        {
            if (fee < 0) throw new ArgumentOutOfRangeException(nameof(courseFees), "Fees cannot be negative.");
            totalFee = checked(totalFee + fee);
        }

        var exact = totalFee * discountPercent / 100m;
        // All values are >= 0, so AwayFromZero is exactly "half up".
        var discount = (long)Math.Round(exact, 0, MidpointRounding.AwayFromZero);
        return new FeeBreakdown(totalFee, discount, totalFee - discount);
    }

    /// <summary>
    /// Splits the (already rounded) total discount across the courses in proportion to their fees, so each course
    /// can show its own discount and payable. Largest-remainder method: every course gets the floor of its exact
    /// share, and the taka left over go one each to the largest fractional parts (ties: earlier course first).
    /// The parts therefore always add up exactly to the total; rounding each course separately would not
    /// (e.g. 3 × ৳101 at 50%: the total discount is 152, but per-course rounding gives 3 × 51 = 153).
    /// </summary>
    public static long[] SplitDiscount(IReadOnlyList<long> courseFees, long totalDiscount)
    {
        var parts = new long[courseFees.Count];
        long totalFee = courseFees.Sum();
        if (totalFee == 0 || totalDiscount == 0) return parts;
        var remainders = new decimal[courseFees.Count];
        long given = 0;
        for (var i = 0; i < courseFees.Count; i++)
        {
            var exact = (decimal)courseFees[i] * totalDiscount / totalFee;
            parts[i] = (long)decimal.Floor(exact);
            remainders[i] = exact - parts[i];
            given += parts[i];
        }
        foreach (var i in Enumerable.Range(0, parts.Length).OrderByDescending(i => remainders[i]).ThenBy(i => i).Take((int)(totalDiscount - given)))
            parts[i]++;
        return parts;
    }

    /// <summary>True when the value has at most two digits after the decimal point.</summary>
    public static bool HasAtMostTwoDecimals(decimal value) => decimal.Round(value, 2) == value;

    /// <summary>True when the value is a whole number (money must be whole taka).</summary>
    public static bool IsWhole(decimal value) => decimal.Truncate(value) == value;
}

public static class ReceiptNumber
{
    public const int MinBranchCode = 101;
    public const int MaxBranchCode = 999;
    public const long MaxSequence = 9_999_999;

    /// <summary>Branch code 101 + sequence 42 → "1010000042". Always 10 digits, never starts with 0.</summary>
    public static string Format(int branchCode, long sequence)
    {
        if (branchCode is < MinBranchCode or > MaxBranchCode)
            throw new ArgumentOutOfRangeException(nameof(branchCode));
        if (sequence is < 1 or > MaxSequence)
            throw new ArgumentOutOfRangeException(nameof(sequence));
        return $"{branchCode:D3}{sequence:D7}";
    }

    public static (int BranchCode, long Sequence) Parse(string receiptNo)
    {
        if (receiptNo.Length != 10 || !receiptNo.All(char.IsAsciiDigit))
            throw new FormatException("A receipt number has exactly 10 digits.");
        return (int.Parse(receiptNo[..3]), long.Parse(receiptNo[3..]));
    }
}
