namespace Functions.Curator.Psn;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

public sealed record PsnDrmDefinition
{
    [JsonPropertyName(PsnJsonNames.ContentType)]
    public string? ContentType { get; init; }

    [JsonPropertyName(PsnJsonNames.DrmContents)]
    [AllowNull]
    public IReadOnlyList<PsnDrmContent> Contents { get => field; init => field = value ?? []; } = [];
}
