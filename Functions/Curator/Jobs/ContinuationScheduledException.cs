namespace Functions.Curator.Jobs;

using System.Globalization;

public sealed class ContinuationScheduledException : Exception
{
    private const string RateLimitedFormat = "Rate limited by {0}; retry scheduled in {1:F0}s.";
    private const string TimeBudgetFormat = "Time budget exhausted with {0} game(s) left; continuation scheduled immediately.";
    private const double NoRetryDelaySeconds = 0;

    private ContinuationScheduledException(
        string message,
        string stoppedReason,
        string? provider,
        double retryAfterSeconds)
        : base(message)
    {
        StoppedReason = stoppedReason;
        Provider = provider;
        RetryAfterSeconds = retryAfterSeconds;
    }

    public string StoppedReason { get; }

    public string? Provider { get; }

    public double RetryAfterSeconds { get; }

    public static ContinuationScheduledException RateLimited(string provider, double retryAfterSeconds) =>
        new(
            string.Format(CultureInfo.InvariantCulture, RateLimitedFormat, provider, retryAfterSeconds),
            JobStoppedReasons.RateLimited,
            provider,
            retryAfterSeconds);

    public static ContinuationScheduledException TimeBudgetExhausted(int remainingCount) =>
        new(
            string.Format(CultureInfo.InvariantCulture, TimeBudgetFormat, remainingCount),
            JobStoppedReasons.TimeBudget,
            provider: null,
            NoRetryDelaySeconds);
}
