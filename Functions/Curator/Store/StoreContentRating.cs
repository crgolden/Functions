namespace Functions.Curator.Store;

using System.Text.Json.Serialization;

public sealed record StoreContentRating
{
    [JsonPropertyName(StoreJsonNames.Authority)]
    public string? Authority { get; init; }

    [JsonPropertyName(StoreJsonNames.Name)]
    public string? Name { get; init; }
}
