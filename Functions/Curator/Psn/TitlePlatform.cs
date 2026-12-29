namespace Functions.Curator.Psn;

using System.Collections.Frozen;

public static class TitlePlatform
{
    public const string Ps5 = "PS5";

    public const string Ps4 = "PS4";

    public const string Ps3 = "PS3";

    public const string PsVita = "PSVITA";

    public const string Psp = "PSP";

    public const string Ps5PlatformId = "ps5";

    public const string Ps4PlatformId = "ps4";

    public const string Ps3PlatformId = "ps3";

    public const string PsVitaPlatformId = "psvita";

    public const string PspPlatformId = "psp";

    public const string Ps5TitleIdPrefix = "PPSA";

    public const string Ps4TitleIdPrefix = "CUSA";

    private const int TitleIdPrefixLength = 4;

    private static readonly string[] Ps3TitleIdPrefixes =
    [
        "BLUS", "BLES", "BLJM", "BLJS", "BCUS", "BCES", "BCJS", "BCAS", "NPUB", "NPEB",
        "NPJB", "NPHB", "NPUA", "NPEA", "NPJA", "NPHA", "NPUO", "NPEO", "NPUX", "NPEX",
    ];

    private static readonly string[] PsVitaTitleIdPrefixes =
    [
        "PCSA", "PCSB", "PCSC", "PCSD", "PCSE", "PCSF", "PCSG", "PCSH", "VLUS", "VCUS",
        "VCJS", "VCAS", "NPVA", "NPVB", "NPVC", "NPVX",
    ];

    private static readonly string[] PspTitleIdPrefixes =
    [
        "UCUS", "UCES", "UCJS", "UCAS", "ULUS", "ULES", "ULJM", "ULJS", "NPUG", "NPEG",
        "NPJG", "NPHG", "NPUZ", "NPEZ", "NPJZ",
    ];

    private static readonly Dictionary<string, string> PlatformByTitleIdPrefix =
        PrefixesOf(Ps5, [Ps5TitleIdPrefix])
            .Concat(PrefixesOf(Ps4, [Ps4TitleIdPrefix]))
            .Concat(PrefixesOf(Ps3, Ps3TitleIdPrefixes))
            .Concat(PrefixesOf(PsVita, PsVitaTitleIdPrefixes))
            .Concat(PrefixesOf(Psp, PspTitleIdPrefixes))
            .ToDictionary(StringComparer.Ordinal);

    private static readonly FrozenSet<string> NonTitlePrefixes = FrozenSet.Create(
        StringComparer.Ordinal,
        "SUBC",
        "SCEA",
        "NPIA",
        "NPUP",
        "NPEP",
        "NPJP",
        "NPUK",
        "NPEK",
        "NPXS",
        "PSNP");

    private static readonly Dictionary<string, string> PlatformIdAliases = new(StringComparer.Ordinal)
    {
        [Ps5PlatformId] = Ps5,
        [Ps4PlatformId] = Ps4,
        [Ps3PlatformId] = Ps3,
        [PsVitaPlatformId] = PsVita,
        [PspPlatformId] = Psp,
    };

    public static string? PlatformForTitleId(string? titleId)
    {
        if (Prefix(titleId) is not { } prefix || NonTitlePrefixes.Contains(prefix))
        {
            return null;
        }

        return PlatformByTitleIdPrefix.GetValueOrDefault(prefix);
    }

    public static bool IsNonTitleEntitlement(string? titleId) =>
        Prefix(titleId) is { } prefix && NonTitlePrefixes.Contains(prefix);

    public static string? NormalizePlatformId(string? platformId) =>
        platformId is null ? null : PlatformIdAliases.GetValueOrDefault(platformId.ToLowerInvariant());

    private static IEnumerable<KeyValuePair<string, string>> PrefixesOf(string platform, string[] prefixes) =>
        prefixes.Select(prefix => KeyValuePair.Create(prefix, platform));

    private static string? Prefix(string? titleId)
    {
        if (string.IsNullOrWhiteSpace(titleId))
        {
            return null;
        }

        return (titleId.Length <= TitleIdPrefixLength ? titleId : titleId[..TitleIdPrefixLength]).ToUpperInvariant();
    }
}
