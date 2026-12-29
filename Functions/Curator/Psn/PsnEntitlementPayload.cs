namespace Functions.Curator.Psn;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

public sealed record PsnEntitlementPayload
{
    internal const string IdPropertyName = "id";

    [JsonPropertyName(IdPropertyName)]
    public string? Id { get; init; }

    [JsonPropertyName(PsnJsonNames.ProductId)]
    public string? ProductId { get; init; }

    [JsonPropertyName(PsnJsonNames.SkuId)]
    public string? SkuId { get; init; }

    [JsonPropertyName(PsnJsonNames.ActiveFlag)]
    public bool? ActiveFlag { get; init; }

    [JsonPropertyName(PsnJsonNames.ActiveDate)]
    public DateTimeOffset? ActiveDate { get; init; }

    [JsonPropertyName(PsnJsonNames.IsGame)]
    public bool? IsGame { get; init; }

    [JsonPropertyName(PsnJsonNames.GameMeta)]
    public PsnGameMeta? GameMeta { get; init; }

    [JsonPropertyName(PsnJsonNames.TitleMeta)]
    public PsnTitleMeta? TitleMeta { get; init; }

    [JsonPropertyName(PsnJsonNames.ConceptMeta)]
    public PsnConceptMeta? ConceptMeta { get; init; }

    [JsonPropertyName(PsnJsonNames.EntitlementAttributes)]
    [AllowNull]
    public IReadOnlyList<PsnEntitlementAttribute> EntitlementAttributes { get => field; init => field = value ?? []; } = [];
}
