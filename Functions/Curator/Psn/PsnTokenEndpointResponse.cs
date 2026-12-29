namespace Functions.Curator.Psn;

using System.Text.Json.Serialization;

public sealed record PsnTokenEndpointResponse
{
    [JsonPropertyName(PsnJsonNames.AccessToken)]
    public string? AccessToken { get; init; }

    [JsonPropertyName(PsnJsonNames.RefreshToken)]
    public string? RefreshToken { get; init; }

    [JsonPropertyName(PsnJsonNames.ExpiresIn)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ExpiresIn { get; init; }

    [JsonPropertyName(PsnJsonNames.RefreshTokenExpiresIn)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? RefreshTokenExpiresIn { get; init; }
}
