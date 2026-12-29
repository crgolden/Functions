namespace Functions.Curator.Rawg;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

public sealed record RawgSearchResult
{
    [JsonPropertyName(RawgJsonNames.Id)]
    public int? Id { get; init; }

    [JsonPropertyName(RawgJsonNames.Name)]
    public string? Name { get; init; }

    [JsonPropertyName(RawgJsonNames.Released)]
    public string? Released { get; init; }

    [JsonPropertyName(RawgJsonNames.Metacritic)]
    public double? Metacritic { get; init; }

    [JsonPropertyName(RawgJsonNames.EsrbRating)]
    public RawgNamed? EsrbRating { get; init; }

    [JsonPropertyName(RawgJsonNames.Platforms)]
    [AllowNull]
    public IReadOnlyList<RawgSearchPlatformEntry> Platforms { get => field; init => field = value ?? []; } = [];
}
