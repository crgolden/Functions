namespace Functions.Curator.Psn;

using System.Text.Json.Serialization;

public sealed record PsnEntitlementAttribute
{
    [JsonPropertyName(PsnJsonNames.PlatformId)]
    public string? PlatformId { get; init; }
}
