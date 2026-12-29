namespace Functions.Curator.Rawg;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

public sealed record RawgGameDetail
{
    [JsonPropertyName(RawgJsonNames.Genres)]
    [AllowNull]
    public IReadOnlyList<RawgNamed> Genres { get => field; init => field = value ?? []; } = [];

    [JsonPropertyName(RawgJsonNames.Developers)]
    [AllowNull]
    public IReadOnlyList<RawgNamed> Developers { get => field; init => field = value ?? []; } = [];

    [JsonPropertyName(RawgJsonNames.Publishers)]
    [AllowNull]
    public IReadOnlyList<RawgNamed> Publishers { get => field; init => field = value ?? []; } = [];

    [JsonPropertyName(RawgJsonNames.Tags)]
    [AllowNull]
    public IReadOnlyList<RawgNamed> Tags { get => field; init => field = value ?? []; } = [];

    [JsonPropertyName(RawgJsonNames.Metacritic)]
    public double? Metacritic { get; init; }

    [JsonPropertyName(RawgJsonNames.Released)]
    public string? Released { get; init; }

    [JsonPropertyName(RawgJsonNames.EsrbRating)]
    public RawgNamed? EsrbRating { get; init; }

    public IReadOnlyList<string> NamesOf(Func<RawgGameDetail, IReadOnlyList<RawgNamed>> selector) =>
        selector(this).Select(entry => entry.Name).OfType<string>().ToList();
}
