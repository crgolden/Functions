namespace Functions.Curator.Store;

using System.Text.Json.Serialization;

public sealed record StoreCategoryPageInfo
{
    [JsonPropertyName(StoreJsonNames.Offset)]
    public int Offset { get; init; }

    [JsonPropertyName(StoreJsonNames.TotalCount)]
    public int TotalCount { get; init; }

    [JsonPropertyName(StoreJsonNames.IsLast)]
    public bool IsLast { get; init; }
}
