namespace Functions.Churches.Crawling;

using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using Functions.Extensions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Azure;

public class ScraperWorker
{
    internal const string SettleLockLostEvent = "scrape.settle-lock-lost";
    internal const string ExpectedFailureEvent = "scrape.expected-failure";
    internal const string UserAgent = "Mozilla/5.0 Churches-Bot/1.0";
    internal const string BlobExtension = ".html";
    internal const string BlobTimestampFormat = "yyyyMMddHHmmss";
    private const int PageTimeoutSeconds = 15;

    private const string UpdateCrawlStatusSql = """
        UPDATE [dbo].[CrawlSources]
        SET [LastCrawledAt] = @Now, [LastStatus] = @Status, [UpdatedAt] = @Now
        WHERE [Id] = @Id
        """;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly BlobServiceClient _blobServiceClient;
    private readonly ChurchQueueSenders _senders;
    private readonly DbConnection _dbConnection;

    public ScraperWorker(
        DbConnection dbConnection,
        IAzureClientFactory<BlobServiceClient> blobServiceClientFactory,
        ChurchQueueSenders senders,
        IHttpClientFactory httpClientFactory)
    {
        _dbConnection = dbConnection;
        _blobServiceClient = blobServiceClientFactory.CreateClient(AzureClientNames.Crgolden);
        _senders = senders;
        _httpClientFactory = httpClientFactory;
    }

    [Function(nameof(ScraperWorker))]
    public async Task Run(
        [ServiceBusTrigger(ChurchQueueNames.ScrapeRequests, Connection = TriggerSettings.ServiceBusConnection, AutoCompleteMessages = false)]
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions messageActions,
        CancellationToken cancellationToken = default)
    {
        var payload = message.ReadJsonPayloadOrNull<ScrapeRequest>();
        if (payload is null)
        {
            await ServiceBusSettlement.SettleAsync(
                () => messageActions.DeadLetterMessageAsync(message, deadLetterReason: DeadLetterReasons.MalformedPayload, cancellationToken: CancellationToken.None),
                SettleLockLostEvent);
            return;
        }

        try
        {
            await ScrapeAsync(payload, cancellationToken);
        }
        catch (Exception ex) when ((ex is HttpRequestException or OperationCanceledException)
            && !cancellationToken.IsCancellationRequested)
        {
            Telemetry.Tracing.RecordHandledFailure(ExpectedFailureEvent, $"{ex.GetType().Name}: {payload.Url}");
            await UpdateCrawlStatusAsync(payload.CrawlSourceId, CrawlStatuses.Failed, cancellationToken);
        }
        catch (Exception)
        {
            await UpdateCrawlStatusAsync(payload.CrawlSourceId, CrawlStatuses.Failed, cancellationToken);
            await ServiceBusSettlement.SettleAsync(
                () => messageActions.AbandonMessageAsync(message, cancellationToken: CancellationToken.None),
                SettleLockLostEvent);
            throw;
        }

        await ServiceBusSettlement.SettleAsync(
            () => messageActions.CompleteMessageAsync(message, CancellationToken.None),
            SettleLockLostEvent);
    }

    private async Task ScrapeAsync(ScrapeRequest payload, CancellationToken cancellationToken)
    {
        using var httpClient = _httpClientFactory.CreateClient();
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        httpClient.Timeout = TimeSpan.FromSeconds(PageTimeoutSeconds);
        var response = await httpClient.GetAsync(payload.Url, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            await UpdateCrawlStatusAsync(payload.CrawlSourceId, CrawlStatuses.Failed, cancellationToken);
            return;
        }

        var html = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var blobPath = await StoreBlobAsync(payload.CrawlSourceId, html, cancellationToken);
        var sender = _senders.For(ChurchQueueNames.ExtractionRequests);
        var extractPayload = JsonSerializer.Serialize(new
        {
            payload.CrawlSourceId,
            BlobPath = blobPath,
            payload.Url,
        });
        await sender.SendMessageAsync(new ServiceBusMessage(extractPayload), cancellationToken);
        await UpdateCrawlStatusAsync(payload.CrawlSourceId, CrawlStatuses.Succeeded, cancellationToken);
    }

    private async Task<string> StoreBlobAsync(Guid crawlSourceId, byte[] html, CancellationToken ct)
    {
        var container = _blobServiceClient.GetBlobContainerClient(BlobContainerNames.Churches);
        var crawledAt = DateTimeOffset.UtcNow.ToString(BlobTimestampFormat, CultureInfo.InvariantCulture);
        var blobName = $"{crawlSourceId}/{crawledAt}{BlobExtension}";
        var blob = container.GetBlobClient(blobName);
        await blob.UploadAsync(BinaryData.FromBytes(html), overwrite: true, cancellationToken: ct);
        return blobName;
    }

    private async Task UpdateCrawlStatusAsync(Guid crawlSourceId, int status, CancellationToken ct)
    {
        if (_dbConnection.State == ConnectionState.Closed)
        {
            await _dbConnection.OpenAsync(ct);
        }

        await using var cmd = _dbConnection.CreateCommand();
        cmd.CommandText = UpdateCrawlStatusSql;
        cmd.AddParam(ChurchSqlParameters.Id, crawlSourceId);
        cmd.AddParam(ChurchSqlParameters.Status, status);
        cmd.AddParam(ChurchSqlParameters.Now, DateTimeOffset.UtcNow);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
