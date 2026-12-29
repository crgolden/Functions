namespace Functions.Curator.Jobs;

using System.Text.Json.Serialization;

public sealed record ScheduledRefreshMessage(
    [property: JsonPropertyName(JobJsonNames.IdentitySub)] Guid IdentitySub,
    [property: JsonPropertyName(JobJsonNames.ScheduledFor)] DateTimeOffset ScheduledFor);
