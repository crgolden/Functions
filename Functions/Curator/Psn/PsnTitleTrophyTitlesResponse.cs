namespace Functions.Curator.Psn;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

public sealed record PsnTitleTrophyTitlesResponse
{
    [JsonPropertyName(PsnJsonNames.Titles)]
    [AllowNull]
    public IReadOnlyList<PsnTitleTrophyTitles> Titles { get => field; init => field = value ?? []; } = [];
}
