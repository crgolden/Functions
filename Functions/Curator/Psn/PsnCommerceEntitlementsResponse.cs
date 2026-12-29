namespace Functions.Curator.Psn;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

public sealed record PsnCommerceEntitlementsResponse
{
    [JsonPropertyName(PsnJsonNames.TotalResults)]
    public int? TotalResults { get; init; }

    [JsonPropertyName(PsnJsonNames.Entitlements)]
    [AllowNull]
    public IReadOnlyList<PsnCommerceEntitlement> Entitlements { get => field; init => field = value ?? []; } = [];
}
