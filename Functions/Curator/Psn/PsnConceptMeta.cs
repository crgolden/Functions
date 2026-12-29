namespace Functions.Curator.Psn;

using System.Text.Json.Serialization;

public sealed record PsnConceptMeta
{
    [JsonPropertyName(PsnJsonNames.ConceptId)]
    public string? ConceptId { get; init; }

    [JsonPropertyName(PsnJsonNames.Name)]
    public string? Name { get; init; }

    [JsonPropertyName(PsnJsonNames.IconUrl)]
    [JsonConverter(typeof(AbsoluteUriConverter))]
    public Uri? IconUrl { get; init; }
}
