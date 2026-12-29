namespace Functions.Curator.Store;

using System.Text.Json.Serialization;

public sealed record StoreGraphError
{
    [JsonPropertyName(StoreJsonNames.Message)]
    public string? Message { get; init; }

    [JsonPropertyName(StoreJsonNames.Extensions)]
    public StoreGraphErrorExtensions? Extensions { get; init; }
}
