namespace Functions.Curator.Library;

using System.Text.Json.Serialization;

public sealed record TrophyProgressRow
{
    [JsonPropertyName(LibraryJsonNames.NpCommunicationId)]
    public string? NpCommunicationId { get; init; }

    [JsonPropertyName(LibraryJsonNames.Percent)]
    public int Percent { get; init; }
}
