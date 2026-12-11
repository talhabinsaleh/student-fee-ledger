using System.Text.RegularExpressions;

namespace FeeLedger.Api.Domain;

public static partial class Mobile
{
    // Bangladeshi mobile numbers: 01 + operator digit 3–9 + 8 digits.
    [GeneratedRegex(@"^01[3-9]\d{8}$")]
    private static partial Regex LocalFormat();

    /// <summary>
    /// Accepts "01712345678", "+8801712345678", "8801712345678", "01712-345678", "017 1234 5678"
    /// (Bangla digits too) and returns "01712345678", or null when it is not a valid BD mobile.
    /// </summary>
    public static string? Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var digits = new System.Text.StringBuilder();
        foreach (var ch in input)
        {
            if (ch is >= '0' and <= '9') digits.Append(ch);
            else if (ch is >= '০' and <= '৯') digits.Append((char)('0' + (ch - '০'))); // Bangla digits
            else if (ch is ' ' or '-' or '+' or '(' or ')') continue;
            else return null;
        }
        var s = digits.ToString();
        if (s.StartsWith("880") && s.Length == 13) s = s[2..];
        return LocalFormat().IsMatch(s) ? s : null;
    }
}
