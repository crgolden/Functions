namespace Functions.Curator.Psn;

using System.Text.Json.Serialization;

public sealed record PsnConceptImage
{
    [JsonPropertyName(PsnJsonNames.Url)]
    [JsonConverter(typeof(AbsoluteUriConverter))]
    public Uri? Url { get; init; }

    [JsonPropertyName(PsnJsonNames.Type)]
    public string? Type { get; init; }
}
