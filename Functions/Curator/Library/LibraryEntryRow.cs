namespace Functions.Curator.Library;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using Functions.Curator.Catalog;
using Functions.Curator.Psn;
using JetBrains.Annotations;

[UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
public sealed record LibraryEntryRow
{
    [JsonPropertyName(LibraryJsonNames.GameId)]
    public Guid GameId { get; init; }

    [JsonPropertyName(LibraryJsonNames.OwnedEdition)]
    public string? OwnedEdition { get; init; }

    [JsonPropertyName(LibraryJsonNames.WinningEntitlementId)]
    public required string WinningEntitlementId { get; init; }

    [JsonPropertyName(LibraryJsonNames.ProductId)]
    public string? ProductId { get; init; }

    [JsonPropertyName(LibraryJsonNames.TitleId)]
    public string? TitleId { get; init; }

    [JsonPropertyName(LibraryJsonNames.IsActive)]
    public bool IsActive { get; init; }

    [JsonPropertyName(LibraryJsonNames.Platforms)]
    [AllowNull]
    public IReadOnlyList<string> Platforms { get => field; init => field = value ?? []; } = [];

    public static LibraryEntryRow ForCanonicalGame(Guid gameId, CanonicalGame game) => new()
    {
        GameId = gameId,
        OwnedEdition = game.CanonicalTitle,
        WinningEntitlementId = game.WinningEntitlementId,
        ProductId = game.ProductId,
        TitleId = game.WinningTitleId,
        IsActive = game.Active,
        Platforms = OwnedPlatforms(game.NativePs5, game.Ps4Eligible, game.Platforms),
    };

    private static List<string> OwnedPlatforms(
        bool nativePs5,
        bool ps4Eligible,
        IReadOnlyList<string> platforms)
    {
        var owned = new List<string>();
        if (nativePs5)
        {
            owned.Add(TitlePlatform.Ps5);
        }

        if (ps4Eligible)
        {
            owned.Add(TitlePlatform.Ps4);
        }

        foreach (var platform in platforms.Where(platform => !owned.Contains(platform, StringComparer.Ordinal)))
        {
            owned.Add(platform);
        }

        return owned;
    }
}
