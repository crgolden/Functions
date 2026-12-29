namespace Functions.Curator.Psn;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

public sealed record PsnTitleTrophyTitles
{
    [JsonPropertyName(PsnJsonNames.NpTitleId)]
    public string? NpTitleId { get; init; }

    [JsonPropertyName(PsnJsonNames.TrophyTitles)]
    [AllowNull]
    public IReadOnlyList<PsnTrophyTitle> TrophyTitles { get => field; init => field = value ?? []; } = [];
}
