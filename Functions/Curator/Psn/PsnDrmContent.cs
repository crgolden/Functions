namespace Functions.Curator.Psn;

using System.Text.Json.Serialization;

public sealed record PsnDrmContent
{
    [JsonPropertyName(PsnJsonNames.ContentSize)]
    public long? ContentSize { get; init; }
}
