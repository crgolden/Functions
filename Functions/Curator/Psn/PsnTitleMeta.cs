namespace Functions.Curator.Psn;

using System.Text.Json.Serialization;

public sealed record PsnTitleMeta
{
    [JsonPropertyName(PsnJsonNames.Name)]
    public string? Name { get; init; }

    [JsonPropertyName(PsnJsonNames.TitleId)]
    public string? TitleId { get; init; }

    [JsonPropertyName(PsnJsonNames.ImageUrl)]
    [JsonConverter(typeof(AbsoluteUriConverter))]
    public Uri? ImageUrl { get; init; }
}
