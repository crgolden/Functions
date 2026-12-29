namespace Functions.Curator.Store;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

public sealed record StoreProductNode
{
    [JsonPropertyName(StoreJsonNames.Id)]
    public string? Id { get; init; }

    [JsonPropertyName(StoreJsonNames.Name)]
    public string? Name { get; init; }

    [JsonPropertyName(StoreJsonNames.NpTitleId)]
    public string? NpTitleId { get; init; }

    [JsonPropertyName(StoreJsonNames.PublisherName)]
    public string? PublisherName { get; init; }

    [JsonPropertyName(StoreJsonNames.ReleaseDate)]
    [JsonConverter(typeof(UnparseableAsNullTimestampConverter))]
    public DateTimeOffset? ReleaseDate { get; init; }

    [JsonPropertyName(StoreJsonNames.Type)]
    public string? Type { get; init; }

    [JsonPropertyName(StoreJsonNames.ContentRating)]
    public StoreContentRating? ContentRating { get; init; }

    [JsonPropertyName(StoreJsonNames.CombinedLocalizedGenres)]
    [AllowNull]
    public IReadOnlyList<StoreLocalizedGenre> Genres { get => field; init => field = value ?? []; } = [];

    [JsonPropertyName(StoreJsonNames.Concept)]
    public StoreConcept? Concept { get; init; }

    [JsonPropertyName(StoreJsonNames.StarRating)]
    public StoreStarRating? StarRating { get; init; }
}
