
using System.Globalization;
using System.Net.Mail;
using System.Text.RegularExpressions;

namespace Coaequo.Modules.Sources.Infrastructure;

public static partial class ProfileClassifier
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    public static string Classify(string text)
    {
        var value = text.AsSpan().Trim();
        if (value.Length == 0)
            return "Whitespace";
        if (AsciiInteger().IsMatch(value))
            return "Integer";
        if (AsciiDecimal().IsMatch(value))
            return "Decimal";
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", Culture, DateTimeStyles.None, out _))
            return "IsoDate";
        var dmy = DateOnly.TryParseExact(value, "dd/MM/yyyy", Culture, DateTimeStyles.None, out var first);
        var mdy = DateOnly.TryParseExact(value, "MM/dd/yyyy", Culture, DateTimeStyles.None, out var second);
        if (dmy || mdy)
            return dmy && mdy && first != second ? "AmbiguousDate" : "SlashDate";
        if (value.Contains('@') && MailAddress.TryCreate(value.ToString(), out var address) && value.SequenceEqual(address.Address))
            return "Email";
        return "Text";
    }

    [GeneratedRegex(@"\A[+-]?[0-9]+\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex AsciiInteger();
    [GeneratedRegex(@"\A[+-]?[0-9]+[.,][0-9]+\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex AsciiDecimal();
}
