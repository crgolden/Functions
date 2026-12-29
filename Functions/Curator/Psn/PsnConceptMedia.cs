namespace Functions.Curator.Psn;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

public sealed record PsnConceptMedia
{
    [JsonPropertyName(PsnJsonNames.Images)]
    [AllowNull]
    public IReadOnlyList<PsnConceptImage> Images { get => field; init => field = value ?? []; } = [];
}
