namespace Functions.Curator.Psn;

using System.Text.Json;
using System.Text.Json.Serialization;

public sealed record PsnCompatibilityNotice
{
    [JsonPropertyName(PsnJsonNames.Type)]
    public string? Type { get; init; }

    [JsonPropertyName(PsnJsonNames.Value)]
    public JsonElement Value { get; init; }
}
