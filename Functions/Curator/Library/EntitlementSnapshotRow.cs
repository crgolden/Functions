namespace Functions.Curator.Library;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using JetBrains.Annotations;

[UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
public sealed record EntitlementSnapshotRow
{
    [JsonPropertyName(EntitlementSnapshotColumns.EntitlementId)]
    public string? EntitlementId { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.ConceptId)]
    public string? ConceptId { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.ProductId)]
    public string? ProductId { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.SkuId)]
    public string? SkuId { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.TitleId)]
    public string? TitleId { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.GameMetaName)]
    public string? GameMetaName { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.ConceptMetaName)]
    public string? ConceptMetaName { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.TitleMetaName)]
    public string? TitleMetaName { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.PackageType)]
    public string? PackageType { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.Active)]
    public bool? Active { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.ActiveDate)]
    public DateTimeOffset? ActiveDate { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.TitleImageUrl)]
    public Uri? TitleImageUrl { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.GameIconUrl)]
    public Uri? GameIconUrl { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.ConceptIconUrl)]
    public Uri? ConceptIconUrl { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.IsGame)]
    public bool? IsGame { get; init; }

    [JsonPropertyName(EntitlementSnapshotColumns.PlatformIds)]
    [AllowNull]
    public IReadOnlyList<string> PlatformIds { get => field; init => field = value ?? []; } = [];

    [JsonPropertyName(EntitlementSnapshotColumns.Raw)]
    public JsonElement Raw { get; init; }

    public static EntitlementSnapshotRow From(EntitlementSnapshot snapshot)
    {
        using var raw = JsonDocument.Parse(
            string.IsNullOrWhiteSpace(snapshot.Raw) ? JsonText.EmptyObject : snapshot.Raw);

        return new EntitlementSnapshotRow
        {
            EntitlementId = snapshot.EntitlementId,
            ConceptId = snapshot.ConceptId,
            ProductId = snapshot.ProductId,
            SkuId = snapshot.SkuId,
            TitleId = snapshot.TitleId,
            GameMetaName = snapshot.GameMetaName,
            ConceptMetaName = snapshot.ConceptMetaName,
            TitleMetaName = snapshot.TitleMetaName,
            PackageType = snapshot.PackageType,
            Active = snapshot.Active,
            ActiveDate = snapshot.ActiveDate?.ToUniversalTime(),
            TitleImageUrl = snapshot.TitleImageUrl,
            GameIconUrl = snapshot.GameIconUrl,
            ConceptIconUrl = snapshot.ConceptIconUrl,
            IsGame = snapshot.IsGame,
            PlatformIds = snapshot.PlatformIds,
            Raw = raw.RootElement.Clone(),
        };
    }
}
