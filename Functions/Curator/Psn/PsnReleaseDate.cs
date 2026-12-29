namespace Functions.Curator.Psn;

using System.Text.Json.Serialization;

public sealed record PsnReleaseDate
{
    [JsonPropertyName(PsnJsonNames.Date)]
    public DateTimeOffset? Date { get; init; }

    [JsonPropertyName(PsnJsonNames.Type)]
    public string? Type { get; init; }
}
