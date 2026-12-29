namespace Functions.Curator.Enrichment;

using System.Globalization;

public sealed class EnrichmentRateLimitException : Exception
{
    private const string RateLimitFormat = "{0} rate limit hit; retry after {1:F0}s";

    public EnrichmentRateLimitException(EnrichmentProvider provider, double retryAfterSeconds)
        : base(string.Format(CultureInfo.InvariantCulture, RateLimitFormat, provider.ToWireName(), retryAfterSeconds))
    {
        Provider = provider;
        RetryAfterSeconds = retryAfterSeconds;
    }

    public EnrichmentProvider Provider { get; }

    public double RetryAfterSeconds { get; }
}
