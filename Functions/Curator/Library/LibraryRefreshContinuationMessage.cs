namespace Functions.Curator.Library;

using System.Text.Json.Serialization;
using Functions.Curator.Jobs;

public sealed record LibraryRefreshContinuationMessage : ICuratorJobMessage
{
    [JsonPropertyName(LibraryJsonNames.RunId)]
    public required Guid RunId { get; init; }

    [JsonPropertyName(LibraryJsonNames.IdentitySub)]
    public required Guid IdentitySub { get; init; }

    [JsonPropertyName(LibraryJsonNames.RemainingGameIds)]
    public required IReadOnlyList<Guid> RemainingGameIds { get; init; }

    [JsonPropertyName(LibraryJsonNames.Provider)]
    public string? Provider { get; init; }

    [JsonPropertyName(LibraryJsonNames.RetryAfterSeconds)]
    public required double RetryAfterSeconds { get; init; }

    [JsonPropertyName(LibraryJsonNames.Seq)]
    public int Seq { get; init; }
}
