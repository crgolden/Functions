namespace Functions.Churches;

using Azure;
using Azure.Messaging.ServiceBus.Administration;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Azure;

public sealed class QueueDepthMonitorJob
{
    internal const string Schedule = "0 */15 * * * *";
    internal const string MonitorCancelledEvent = "servicebus.monitor-cancelled";
    internal const string AdminRequestFailedEvent = "servicebus.admin-auth-failed";

    internal static readonly string[] QueueNames =
    [
        ChurchQueueNames.Email,
        ChurchQueueNames.ScrapeRequests,
        ChurchQueueNames.ExtractionRequests,
        ChurchQueueNames.EnrichmentRequests,
        ChurchQueueNames.GeocodingRequests,
        ChurchQueueNames.ConfidenceRequests,
        ChurchQueueNames.Contributions,
    ];

    private readonly ServiceBusAdministrationClient _adminClient;
    private readonly Telemetry _telemetry;

    public QueueDepthMonitorJob(IAzureClientFactory<ServiceBusAdministrationClient> adminClientFactory, Telemetry telemetry)
    {
        _adminClient = adminClientFactory.CreateClient(AzureClientNames.Crgolden);
        _telemetry = telemetry;
    }

    [Function(nameof(QueueDepthMonitorJob))]
    public Task Run(
        [TimerTrigger(Schedule)] TimerInfo timer,
        CancellationToken cancellationToken = default) =>
        Task.WhenAll(QueueNames.Select(queue => RecordQueueDepthAsync(queue, cancellationToken)));

    private async Task RecordQueueDepthAsync(string queue, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            Telemetry.Tracing.RecordHandledFailure(MonitorCancelledEvent, queue);
            return;
        }

        try
        {
            var runtimeProperties = await _adminClient.GetQueueRuntimePropertiesAsync(queue, cancellationToken);
            _telemetry.RecordQueueDepth(queue, runtimeProperties.Value.ActiveMessageCount, runtimeProperties.Value.DeadLetterMessageCount);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Telemetry.Tracing.RecordHandledFailure(MonitorCancelledEvent, queue);
        }
        catch (RequestFailedException ex)
        {
            Telemetry.Tracing.RecordHandledFailure(AdminRequestFailedEvent, $"{queue}: {ex.Message}");
        }
    }
}
