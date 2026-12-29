namespace Functions.Curator.Psn;

using System.Text.Json.Serialization;

public sealed record PsnTrophyTitle
{
    [JsonPropertyName(PsnJsonNames.NpCommunicationId)]
    public string? NpCommunicationId { get; init; }

    [JsonPropertyName(PsnJsonNames.TrophyTitleName)]
    public string? TrophyTitleName { get; init; }

    [JsonPropertyName(PsnJsonNames.Progress)]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public int? Progress { get; init; }
}
