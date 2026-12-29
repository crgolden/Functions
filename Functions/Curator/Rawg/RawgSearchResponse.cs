namespace Functions.Curator.Rawg;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

public sealed record RawgSearchResponse
{
    [JsonPropertyName(RawgJsonNames.Results)]
    [AllowNull]
    public IReadOnlyList<RawgSearchResult> Results { get => field; init => field = value ?? []; } = [];
}
