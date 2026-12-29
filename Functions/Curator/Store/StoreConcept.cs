namespace Functions.Curator.Store;

using System.Text.Json.Serialization;

public sealed record StoreConcept
{
    [JsonPropertyName(StoreJsonNames.Id)]
    public string? Id { get; init; }
}
