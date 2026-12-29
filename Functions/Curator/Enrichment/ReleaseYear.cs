namespace Functions.Curator.Enrichment;

using System.Globalization;

public static class ReleaseYear
{
    private const int YearDigitCount = 4;

    public static int? FromDate(DateOnly? released) => released?.Year;

    public static int? FromText(string? released)
    {
        if (string.IsNullOrWhiteSpace(released))
        {
            return null;
        }

        var prefix = released.Length >= YearDigitCount ? released[..YearDigitCount] : released;
        return prefix.Length == YearDigitCount && prefix.All(char.IsAsciiDigit)
            ? int.Parse(prefix, CultureInfo.InvariantCulture)
            : null;
    }
}
