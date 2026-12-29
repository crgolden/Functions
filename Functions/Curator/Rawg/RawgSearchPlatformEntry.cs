namespace Functions.Curator.Rawg;

using System.Text.Json.Serialization;

public sealed record RawgSearchPlatformEntry
{
    [JsonPropertyName(RawgJsonNames.Platform)]
    public RawgSearchPlatform? Platform { get; init; }
}
