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
