namespace Functions.Curator.Rawg;

using System.Globalization;
using Functions.Curator.Enrichment;

public sealed class RawgApiException : Exception, IProviderApiFailure
{
    private const string FailedStatusFormat = "RAWG request failed with status {0}";

    public RawgApiException(int statusCode, double? retryAfterSeconds, string? providerDetail)
        : base(string.Format(CultureInfo.InvariantCulture, FailedStatusFormat, statusCode))
    {
        StatusCode = statusCode;
        RetryAfterSeconds = retryAfterSeconds;
        ProviderDetail = providerDetail;
    }

    public RawgApiException()
    {
    }

    public RawgApiException(string message)
        : base(message)
    {
    }

    public RawgApiException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public int StatusCode { get; }

    public double? RetryAfterSeconds { get; }

    public string? ProviderDetail { get; }
}
