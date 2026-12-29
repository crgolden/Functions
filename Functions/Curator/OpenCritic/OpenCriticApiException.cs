namespace Functions.Curator.OpenCritic;

using System.Globalization;
using Functions.Curator.Enrichment;

public sealed class OpenCriticApiException : Exception, IProviderApiFailure
{
    private const string FailedStatusFormat = "OpenCritic request failed with status {0}";

    public OpenCriticApiException(int statusCode, double? retryAfterSeconds, string? providerDetail)
        : base(string.Format(CultureInfo.InvariantCulture, FailedStatusFormat, statusCode))
    {
        StatusCode = statusCode;
        RetryAfterSeconds = retryAfterSeconds;
        ProviderDetail = providerDetail;
    }

    public OpenCriticApiException()
    {
    }

    public OpenCriticApiException(string message)
        : base(message)
    {
    }

    public OpenCriticApiException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public int StatusCode { get; }

    public double? RetryAfterSeconds { get; }

    public string? ProviderDetail { get; }

    public IReadOnlyList<OpenCriticGame> PartialGames { get; set; } = [];

    public int? PartialNextSkip { get; set; }
}
