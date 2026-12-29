namespace Functions.Churches;

using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shared.Domain;

public static partial class Normalizer
{
    internal const string NorthAmericanE164Prefix = "+1";
    internal const int NationalPhoneLength = 10;
    internal const int CountryCodePhoneLength = NationalPhoneLength + 1;
    internal const int ZipLength = 5;
    internal const int StateCodeLength = 2;
    internal const string InsecureScheme = "http://";
    internal const string SecureScheme = "https://";
    internal const string NonDigitPattern = @"\D";

    internal static readonly FrozenDictionary<string, string> StateCodesByFullName = FrozenDictionary.Create<string, string>(
        StringComparer.Ordinal,
        new("alabama", "AL"),
        new("alaska", "AK"),
        new("arizona", "AZ"),
        new("arkansas", "AR"),
        new("california", "CA"),
        new("colorado", "CO"),
        new("connecticut", "CT"),
        new("delaware", "DE"),
        new("district of columbia", "DC"),
        new("washington, d.c.", "DC"),
        new("washington dc", "DC"),
        new("florida", "FL"),
        new("georgia", "GA"),
        new("hawaii", "HI"),
        new("idaho", "ID"),
        new("illinois", "IL"),
        new("indiana", "IN"),
        new("iowa", "IA"),
        new("kansas", "KS"),
        new("kentucky", "KY"),
        new("louisiana", "LA"),
        new("maine", "ME"),
        new("maryland", "MD"),
        new("massachusetts", "MA"),
        new("michigan", "MI"),
        new("minnesota", "MN"),
        new("mississippi", "MS"),
        new("missouri", "MO"),
        new("montana", "MT"),
        new("nebraska", "NE"),
        new("nevada", "NV"),
        new("new hampshire", "NH"),
        new("new jersey", "NJ"),
        new("new mexico", "NM"),
        new("new york", "NY"),
        new("north carolina", "NC"),
        new("north dakota", "ND"),
        new("ohio", "OH"),
        new("oklahoma", "OK"),
        new("oregon", "OR"),
        new("pennsylvania", "PA"),
        new("rhode island", "RI"),
        new("south carolina", "SC"),
        new("south dakota", "SD"),
        new("tennessee", "TN"),
        new("texas", "TX"),
        new("utah", "UT"),
        new("vermont", "VT"),
        new("virginia", "VA"),
        new("washington", "WA"),
        new("west virginia", "WV"),
        new("w. va.", "WV"),
        new("w.va.", "WV"),
        new("wisconsin", "WI"),
        new("wyoming", "WY"));

    public static string? NormalizeBlank(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var visible = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            var category = char.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.Format)
            {
                continue;
            }

            visible.Append(category == UnicodeCategory.SpaceSeparator ? ' ' : ch);
        }

        var collapsed = string.Join(' ', visible.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();
        return collapsed.Length == 0 ? null : collapsed;
    }

    public static string? GetJsonString(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? NormalizeBlank(value.GetString())
            : null;

    public static string? NormalizePhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
        {
            return null;
        }

        var digits = DigitsOnly().Replace(phone, string.Empty);

        if (digits.Length == CountryCodePhoneLength && digits[0] == '1')
        {
            digits = digits[1..];
        }

        return digits.Length == NationalPhoneLength ? $"{NorthAmericanE164Prefix}{digits}" : null;
    }

    public static string? NormalizeZip(string? zip)
    {
        if (string.IsNullOrWhiteSpace(zip))
        {
            return null;
        }

        var digits = DigitsOnly().Replace(zip, string.Empty);
        return digits.Length >= ZipLength ? digits[..ZipLength] : null;
    }

    public static string? NormalizeWebsite(string? website)
    {
        if (string.IsNullOrWhiteSpace(website))
        {
            return null;
        }

        website = website.Split(';')[0];

        website = website.Trim().TrimEnd('/');

        if (!website.StartsWith(InsecureScheme, StringComparison.OrdinalIgnoreCase) &&
            !website.StartsWith(SecureScheme, StringComparison.OrdinalIgnoreCase))
        {
            website = SecureScheme + website;
        }

        if (website.StartsWith(InsecureScheme, StringComparison.OrdinalIgnoreCase))
        {
            website = SecureScheme + website[InsecureScheme.Length..];
        }

        return website;
    }

    public static string? NormalizeState(string? state)
    {
        if (string.IsNullOrWhiteSpace(state))
        {
            return null;
        }

        var trimmed = state.Trim();

        if (trimmed.Length == StateCodeLength && char.IsLetter(trimmed[0]) && char.IsLetter(trimmed[1]))
        {
            return InUspsSet(trimmed.ToUpperInvariant());
        }

        var mapped = FullStateNameToCode(trimmed);
        if (mapped is not null)
        {
            return mapped;
        }

        var letters = new string(trimmed.Where(char.IsLetter).ToArray());
        return letters.Length == StateCodeLength ? InUspsSet(letters.ToUpperInvariant()) : null;
    }

    private static string? InUspsSet(string code) => StateCodes.TryParse(code, out _) ? code : null;

    private static string? FullStateNameToCode(string state) =>
        StateCodesByFullName.GetValueOrDefault(state.Trim().ToLowerInvariant());

    [GeneratedRegex(NonDigitPattern)]
    private static partial Regex DigitsOnly();
}
