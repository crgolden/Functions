namespace Functions.Curator.Psn;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

public sealed record PsnTrophyTitlesResponse
{
    [JsonPropertyName(PsnJsonNames.TrophyTitles)]
    [AllowNull]
    public IReadOnlyList<PsnTrophyTitle> TrophyTitles { get => field; init => field = value ?? []; } = [];

    [JsonPropertyName(PsnJsonNames.NextOffset)]
    public int? NextOffset { get; init; }

    [JsonPropertyName(PsnJsonNames.TotalItemCount)]
    public int? TotalItemCount { get; init; }
}
