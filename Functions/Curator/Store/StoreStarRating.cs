namespace Functions.Curator.Store;

using System.Text.Json.Serialization;

public sealed record StoreStarRating
{
    [JsonPropertyName(StoreJsonNames.AverageRating)]
    public double? AverageRating { get; init; }

    [JsonPropertyName(StoreJsonNames.TotalRatingsCount)]
    public int? TotalRatingsCount { get; init; }
}
