namespace Functions.Curator.Psn;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

public sealed record PsnConceptPayload
{
    [JsonPropertyName(PsnJsonNames.Id)]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long? Id { get; init; }

    [JsonPropertyName(PsnJsonNames.Name)]
    public string? Name { get; init; }

    [JsonPropertyName(PsnJsonNames.Type)]
    public string? Type { get; init; }

    [JsonPropertyName(PsnJsonNames.PublisherName)]
    public string? PublisherName { get; init; }

    [JsonPropertyName(PsnJsonNames.MinimumAge)]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public int? MinimumAge { get; init; }

    [JsonPropertyName(PsnJsonNames.ReleaseDate)]
    public PsnReleaseDate? ReleaseDate { get; init; }

    [JsonPropertyName(PsnJsonNames.ContentRating)]
    public PsnContentRating? ContentRating { get; init; }

    [JsonPropertyName(PsnJsonNames.StarRating)]
    public PsnStarRating? StarRating { get; init; }

    [JsonPropertyName(PsnJsonNames.Genres)]
    [AllowNull]
    public IReadOnlyList<string> Genres { get => field; init => field = value ?? []; } = [];

    [JsonPropertyName(PsnJsonNames.TitleIds)]
    [AllowNull]
    public IReadOnlyList<string> TitleIds { get => field; init => field = value ?? []; } = [];

    [JsonPropertyName(PsnJsonNames.Media)]
    public PsnConceptMedia? Media { get; init; }

    [JsonPropertyName(PsnJsonNames.CompatibilityNotices)]
    [AllowNull]
    public IReadOnlyList<PsnCompatibilityNotice> CompatibilityNotices { get => field; init => field = value ?? []; } = [];
}
