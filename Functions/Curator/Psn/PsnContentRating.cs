namespace Functions.Curator.Psn;

using System.Text.Json.Serialization;

public sealed record PsnContentRating
{
    [JsonPropertyName(PsnJsonNames.Name)]
    public string? Name { get; init; }

    [JsonPropertyName(PsnJsonNames.Description)]
    public string? Description { get; init; }

    [JsonPropertyName(PsnJsonNames.Authority)]
    public string? Authority { get; init; }
}
