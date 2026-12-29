namespace Functions.Tests.Unit;

using System.Globalization;
using System.Net;
using Functions.Curator;
using Functions.Curator.OpenCritic;
using Functions.Tests.Unit.TestSupport;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Configuration;
using static Shared.Testing.Generated;

[Trait("Category", "Unit")]
public sealed class OpenCriticCacheSweepTests
{
    [Fact]
    public async Task Run_SpendsNoQuotaAndOpensNoConnection_WhenNoKeyIsConfigured()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Throws(
            new InvalidOperationException("The sweep must not call OpenCritic when unconfigured."));
        var sweep = NewSweep(dataSource, handler);

        // Act
        await sweep.Run(new TimerInfo(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(handler.Requests);
        Assert.Equal(ElementCountConstants.None, dataSource.ConnectionsCreated);
    }

    [Fact]
    public async Task Run_SpendsNoQuotaAndOpensNoConnection_WhenEveryIndexedKeyIsBlank()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Throws(
            new InvalidOperationException("The sweep must not call OpenCritic when unconfigured."));
        var sweep = NewSweep(dataSource, handler, Generated.NewBlankRun(), Generated.NewBlankRun());

        // Act
        await sweep.Run(new TimerInfo(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(handler.Requests);
        Assert.Equal(ElementCountConstants.None, dataSource.ConnectionsCreated);
    }

    [Fact]
    public async Task Run_RotatesAcrossEveryConfiguredIndexedKey_WhenAnEarlierKeyIsRejected()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Sequence(
            new HttpResponseMessage(HttpStatusCode.Unauthorized),
            Json(HttpStatusCode.OK, JsonSyntaxFixtureConstants.EmptyArray),
            Json(HttpStatusCode.OK, JsonSyntaxFixtureConstants.EmptyArray));
        var rejectedKey = NewRapidApiKey();
        var survivingKey = NewRapidApiKey();
        var sweep = NewSweep(dataSource, handler, rejectedKey, survivingKey);

        // Act
        await sweep.Run(new TimerInfo(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(rejectedKey, SentRapidApiKey(handler.Requests[0]));
        Assert.Equal(survivingKey, SentRapidApiKey(handler.Requests[1]));
    }

    [Fact]
    public async Task Run_DoesNotRetryARejectedKeyOnTheNextPlatform_SoOneRunSpendsOneWastedRequestNotOnePerPlatform()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Sequence(
            new HttpResponseMessage(HttpStatusCode.Unauthorized),
            Json(HttpStatusCode.OK, JsonSyntaxFixtureConstants.EmptyArray),
            Json(HttpStatusCode.OK, JsonSyntaxFixtureConstants.EmptyArray));
        var rejectedKey = NewRapidApiKey();
        var survivingKey = NewRapidApiKey();
        var sweep = NewSweep(dataSource, handler, rejectedKey, survivingKey);

        // Act
        await sweep.Run(new TimerInfo(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            [rejectedKey, survivingKey, survivingKey],
            handler.Requests.Select(request => request.Headers.GetValues(OpenCriticClient.RapidApiKeyHeader).Single()));
    }

    private static OpenCriticCacheSweep NewSweep(
        FakeDbDataSource dataSource,
        StubHttpMessageHandler handler,
        params string[] rapidApiKeys)
    {
        var indexedKeys = rapidApiKeys.Select((rapidApiKey, index) => new KeyValuePair<string, string?>(
            ConfigurationPath.Combine(CuratorConfigurationKeys.OpenCriticRapidApiKey, index.ToString(CultureInfo.InvariantCulture)),
            rapidApiKey));
        var pageBudget = Generated.NewCount();
        var maxPagesPerRun = new KeyValuePair<string, string?>(
            CuratorConfigurationKeys.OpenCriticSweepMaxPages,
            pageBudget.ToString(CultureInfo.InvariantCulture));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(indexedKeys.Append(maxPagesPerRun)).Build();
        return new OpenCriticCacheSweep(
            new OpenCriticCacheRepository(dataSource),
            new OpenCriticClient(new HttpClient(handler), NewProviderBaseAddress(), NullOpenCriticRateLimiter.Unthrottled),
            configuration,
            TelemetryHarness.Shared.Telemetry);
    }

    private static string SentRapidApiKey(HttpRequestMessage request) =>
        request.Headers.GetValues(OpenCriticClient.RapidApiKeyHeader).Single();

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        JsonResponse.WithStatus(status, body);
}
