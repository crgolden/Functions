namespace Functions.Curator.OpenCritic;

using System.Diagnostics;
using Functions.Curator.Enrichment;
using Functions.Extensions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Configuration;

public sealed class OpenCriticCacheSweep
{
    internal const string Schedule = "0 0 5 * * *";

    private const string SweepSkippedEvent = "curator.opencritic.sweep-skipped";
    private const string SweepCursorContendedEvent = "curator.opencritic.sweep-cursor-contended";
    private const string SweepKeysRejectedEvent = "curator.opencritic.sweep-keys-rejected";
    private const string SweepKeysRateLimitedEvent = "curator.opencritic.sweep-keys-rate-limited";
    private const string NoKeyDetail = $"No {CuratorConfigurationKeys.OpenCriticRapidApiKey} is configured.";
    private const string PlatformsTagName = "platforms";

    private readonly OpenCriticCacheRepository _repository;
    private readonly IOpenCriticClient _client;
    private readonly IReadOnlyList<string> _rapidApiKeys;
    private readonly int _maxPagesPerRun;
    private readonly Telemetry _telemetry;

    public OpenCriticCacheSweep(
        OpenCriticCacheRepository repository,
        IOpenCriticClient client,
        IConfiguration configuration,
        Telemetry telemetry)
    {
        _repository = repository;
        _client = client;
        _telemetry = telemetry;
        _rapidApiKeys = configuration.ConfiguredValues(CuratorConfigurationKeys.OpenCriticRapidApiKey);
        _maxPagesPerRun = configuration.GetRequired<int>(CuratorConfigurationKeys.OpenCriticSweepMaxPages);
    }

    [Function(nameof(OpenCriticCacheSweep))]
    public async Task Run(
        [TimerTrigger(Schedule)] TimerInfo timer,
        CancellationToken cancellationToken)
    {
        if (_rapidApiKeys.Count == 0)
        {
            Telemetry.Tracing.RecordHandledFailure(
                SweepSkippedEvent, NoKeyDetail);
            return;
        }

        var credentials = _rapidApiKeys
            .Select(key => new OpenCriticCredential { RapidApiKey = key })
            .ToArray();
        var refresher = new OpenCriticAdminRefreshService(
            _repository, _client, credentials, _maxPagesPerRun);

        try
        {
            var outcome = await refresher.RefreshCacheAsync(OpenCriticPlatforms.All, cancellationToken);
            _telemetry.OpenCriticSweepFetched(outcome.GamesFetched);
            if (outcome.ContendedPlatforms.Count > 0)
            {
                Telemetry.Tracing.RecordEvent(SweepCursorContendedEvent, new ActivityTagsCollection
                {
                    { PlatformsTagName, string.Join(", ", outcome.ContendedPlatforms) },
                });
            }
        }
        catch (EnrichmentAuthException exception)
        {
            Telemetry.Tracing.RecordHandledException(SweepKeysRejectedEvent, exception);
        }
        catch (EnrichmentRateLimitException exception)
        {
            Telemetry.Tracing.RecordHandledException(SweepKeysRateLimitedEvent, exception);
        }
    }
}
