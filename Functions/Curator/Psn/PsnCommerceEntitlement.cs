namespace Functions.Curator.Psn;

using System.Text.Json.Serialization;

public sealed record PsnCommerceEntitlement
{
    [JsonPropertyName(PsnJsonNames.Id)]
    public string? Id { get; init; }

    [JsonPropertyName(PsnJsonNames.DrmDef)]
    public PsnDrmDefinition? DrmDefinition { get; init; }
}
