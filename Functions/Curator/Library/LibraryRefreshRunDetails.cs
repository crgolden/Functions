namespace Functions.Curator.Library;

using Functions.Curator.Jobs;

public static class LibraryRefreshRunDetails
{
    private const string PausedSuffix = "paused";
    private const string StoodDownSuffix = "stood down";

    public static string Paused(Guid runId) => $"{runId} {PausedSuffix}";

    public static string StoodDown(Guid runId) => $"{runId} {StoodDownSuffix}";

    public static Func<Exception, string?> PlannedStop(Guid runId) =>
        exception => exception switch
        {
            ContinuationScheduledException => Paused(runId),
            JobRunStoodDownException => StoodDown(runId),
            _ => null,
        };
}
