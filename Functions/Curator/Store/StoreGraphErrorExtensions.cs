namespace Functions.Curator.Store;

using System.Text.Json.Serialization;

public sealed record StoreGraphErrorExtensions
{
    [JsonPropertyName(StoreJsonNames.Code)]
    public string? Code { get; init; }
}
