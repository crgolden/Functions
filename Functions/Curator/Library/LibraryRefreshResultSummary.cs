namespace Functions.Curator.Library;

using System.Text.Json.Serialization;

public sealed record LibraryRefreshResultSummary
{
    [JsonPropertyName(LibraryJsonNames.RawgEnrichedTitles)]
    public IReadOnlyList<string> RawgEnrichedTitles { get; init; } = [];

    [JsonPropertyName(LibraryJsonNames.OpencriticEnrichedTitles)]
    public IReadOnlyList<string> OpenCriticEnrichedTitles { get; init; } = [];

    [JsonPropertyName(LibraryJsonNames.OpencriticTopupIncomplete)]
    public bool OpenCriticTopupIncomplete { get; init; }

    [JsonPropertyName(LibraryJsonNames.RejectedProviders)]
    public IReadOnlyList<string> RejectedProviders { get; init; } = [];

    [JsonPropertyName(LibraryJsonNames.UnavailableProviders)]
    public IReadOnlyList<string> UnavailableProviders { get; init; } = [];
}
