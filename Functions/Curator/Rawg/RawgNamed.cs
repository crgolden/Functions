namespace Functions.Curator.Rawg;

using System.Text.Json.Serialization;

public sealed record RawgNamed
{
    [JsonPropertyName(RawgJsonNames.Name)]
    public string? Name { get; init; }
}
