namespace Functions.Curator.Psn;

using System.Text.Json.Serialization;

public sealed record PsnGameMeta
{
    [JsonPropertyName(PsnJsonNames.Name)]
    public string? Name { get; init; }

    [JsonPropertyName(PsnJsonNames.PackageType)]
    public string? PackageType { get; init; }

    [JsonPropertyName(PsnJsonNames.Type)]
    public string? Type { get; init; }

    [JsonPropertyName(PsnJsonNames.IconUrl)]
    [JsonConverter(typeof(AbsoluteUriConverter))]
    public Uri? IconUrl { get; init; }
}
