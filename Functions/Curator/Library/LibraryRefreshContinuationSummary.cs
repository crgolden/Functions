namespace Functions.Curator.Library;

using System.Text.Json.Serialization;
using JetBrains.Annotations;

[UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
public sealed record LibraryRefreshContinuationSummary
{
    [JsonPropertyName(LibraryJsonNames.RawgEnrichedTitles)]
    public IReadOnlyList<string> RawgEnrichedTitles { get; init; } = [];

    [JsonPropertyName(LibraryJsonNames.OpencriticEnrichedTitles)]
    public IReadOnlyList<string> OpenCriticEnrichedTitles { get; init; } = [];

    [JsonPropertyName(LibraryJsonNames.OpencriticTopupIncomplete)]
    public bool OpenCriticTopupIncomplete { get; init; }

    [JsonPropertyName(LibraryJsonNames.StoppedReason)]
    public required string StoppedReason { get; init; }

    [JsonPropertyName(LibraryJsonNames.RateLimitedProvider)]
    public string? RateLimitedProvider { get; init; }

    [JsonPropertyName(LibraryJsonNames.RetryAfterSeconds)]
    public double RetryAfterSeconds { get; init; }

    [JsonPropertyName(LibraryJsonNames.RemainingCount)]
    public int RemainingCount { get; init; }

    [JsonPropertyName(LibraryJsonNames.RejectedProviders)]
    public IReadOnlyList<string> RejectedProviders { get; init; } = [];

    [JsonPropertyName(LibraryJsonNames.UnavailableProviders)]
    public IReadOnlyList<string> UnavailableProviders { get; init; } = [];
}
