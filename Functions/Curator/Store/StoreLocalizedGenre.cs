namespace Functions.Curator.Store;

using System.Text.Json.Serialization;

public sealed record StoreLocalizedGenre
{
    [JsonPropertyName(StoreJsonNames.Value)]
    public string? Value { get; init; }
}
