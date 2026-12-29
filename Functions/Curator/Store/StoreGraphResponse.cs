namespace Functions.Curator.Store;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

public sealed record StoreGraphResponse
{
    [JsonPropertyName(StoreJsonNames.Data)]
    public StoreGraphData? Data { get; init; }

    [JsonPropertyName(StoreJsonNames.Message)]
    public string? Message { get; init; }

    [JsonPropertyName(StoreJsonNames.Errors)]
    [AllowNull]
    public IReadOnlyList<StoreGraphError> Errors { get => field; init => field = value ?? []; } = [];
}
