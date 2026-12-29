namespace Functions.Churches.Extraction;

using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Dom;
using Azure;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using Functions.Extensions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Azure;

public partial class ExtractorWorker
{
    internal const decimal AddressFieldConfidenceWeight = 0.2m;

    internal const decimal ContactConfidenceWeight = 0.1m;

    internal const string MailtoPrefix = "mailto:";

    internal const string HeadingSelector = "h1";
    internal const string MailtoLinkSelector = "a[href^='" + MailtoPrefix + "']";

    private const decimal Tier2Threshold = 0.5m;

    private readonly BlobServiceClient _blobServiceClient;
    private readonly ChurchQueueSenders _senders;

    public ExtractorWorker(
        IAzureClientFactory<BlobServiceClient> blobServiceClientFactory,
        ChurchQueueSenders senders)
    {
        _blobServiceClient = blobServiceClientFactory.CreateClient(AzureClientNames.Crgolden);
        _senders = senders;
    }

    [Function(nameof(ExtractorWorker))]
    public async Task Run(
        [ServiceBusTrigger(ChurchQueueNames.ExtractionRequests, Connection = TriggerSettings.ServiceBusConnection, AutoCompleteMessages = false)]
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions messageActions,
        CancellationToken cancellationToken = default)
    {
        var payload = message.ReadJsonPayloadOrNull<ExtractionRequest>();
        if (payload is null)
        {
            await ServiceBusSettlement.DeadLetterAsync(messageActions, message, DeadLetterReasons.MalformedPayload);
            return;
        }

        var html = await DownloadBlobAsync(payload.BlobPath, cancellationToken);
        if (html is null)
        {
            await ServiceBusSettlement.CompleteAsync(messageActions, message);
            return;
        }

        var result = await ExtractFromHtmlAsync(html, payload.Url);

        if (result.Confidence >= Tier2Threshold && !string.IsNullOrWhiteSpace(result.City))
        {
            await _senders.For(ChurchQueueNames.GeocodingRequests).SendMessageAsync(
                new ServiceBusMessage(JsonSerializer.Serialize(new GeocodingRequest(
                    payload.CrawlSourceId,
                    result.CanonicalName,
                    result.Street,
                    result.City,
                    result.State,
                    result.Zip,
                    result.PhoneNumber,
                    result.Website,
                    result.EmailAddress,
                    WorshipStyle: 0,
                    PrimaryLanguage: ChurchDefaults.PrimaryLanguage,
                    AcceptsLGBTQ: null,
                    WheelchairAccessible: null,
                    HasNursery: null,
                    HasYouthProgram: null,
                    result.Confidence))),
                cancellationToken);
        }
        else
        {
            var pageText = await EnrichmentWorker.BuildPageContentAsync(html);
            await _senders.For(ChurchQueueNames.EnrichmentRequests).SendMessageAsync(
                new ServiceBusMessage(JsonSerializer.Serialize(new EnrichmentRequest(
                    payload.CrawlSourceId,
                    payload.Url,
                    pageText,
                    new EnrichmentPartialData(result.CanonicalName, result.Street, result.City, result.State, result.Zip)))),
                cancellationToken);
        }

        await ServiceBusSettlement.CompleteAsync(messageActions, message);
    }

    internal static string? ExtractPhone(IDocument doc)
    {
        var itemprop = doc.QuerySelector(MicrodataProperties.Selector(MicrodataProperties.Telephone))?.TextContent.Trim();
        if (!string.IsNullOrWhiteSpace(itemprop))
        {
            return itemprop;
        }

        var body = doc.Body?.TextContent;
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        var match = PhonePattern().Match(body);
        return match.Success ? match.Value.Trim() : null;
    }

    internal static async Task<ExtractionResult> ExtractFromHtmlAsync(string html, string url)
    {
        var config = Configuration.Default;
        var context = BrowsingContext.New(config);
        var document = await context.OpenAsync(req => req.Content(html));

        var name = Normalizer.NormalizeBlank(document.QuerySelector(MicrodataProperties.Selector(MicrodataProperties.Name))?.TextContent)
                   ?? Normalizer.NormalizeBlank(document.QuerySelector(HeadingSelector)?.TextContent)
                   ?? Normalizer.NormalizeBlank(document.Title);
        var street = Normalizer.NormalizeBlank(document.QuerySelector(MicrodataProperties.Selector(MicrodataProperties.StreetAddress))?.TextContent);
        var city = Normalizer.NormalizeBlank(document.QuerySelector(MicrodataProperties.Selector(MicrodataProperties.AddressLocality))?.TextContent);
        var state = Normalizer.NormalizeBlank(document.QuerySelector(MicrodataProperties.Selector(MicrodataProperties.AddressRegion))?.TextContent);
        var zip = Normalizer.NormalizeBlank(document.QuerySelector(MicrodataProperties.Selector(MicrodataProperties.PostalCode))?.TextContent);
        var phone = ExtractPhone(document);
        var emailHref = document.QuerySelector($"{MicrodataProperties.Selector(MicrodataProperties.Email)}, {MailtoLinkSelector}")?.GetAttribute(AttributeNames.Href);
        var email = Normalizer.NormalizeBlank(emailHref?.Replace(MailtoPrefix, string.Empty, StringComparison.Ordinal));

        var confidence = 0m;
        if (!string.IsNullOrWhiteSpace(name))
        {
            confidence += AddressFieldConfidenceWeight;
        }

        if (!string.IsNullOrWhiteSpace(city))
        {
            confidence += AddressFieldConfidenceWeight;
        }

        if (!string.IsNullOrWhiteSpace(state))
        {
            confidence += AddressFieldConfidenceWeight;
        }

        if (!string.IsNullOrWhiteSpace(zip))
        {
            confidence += AddressFieldConfidenceWeight;
        }

        if (!string.IsNullOrWhiteSpace(phone) || !string.IsNullOrWhiteSpace(email))
        {
            confidence += ContactConfidenceWeight;
        }

        return new ExtractionResult(
            CanonicalName: name,
            Street: street,
            City: city,
            State: state,
            Zip: zip,
            PhoneNumber: phone,
            Website: url,
            EmailAddress: email,
            Confidence: confidence);
    }

    [GeneratedRegex(@"\(?\d{3}\)?[\s\-\.]\d{3}[\s\-\.]\d{4}")]
    private static partial Regex PhonePattern();

    private async Task<string?> DownloadBlobAsync(string blobPath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(blobPath))
        {
            return null;
        }

        var container = _blobServiceClient.GetBlobContainerClient(BlobContainerNames.Churches);
        var blob = container.GetBlobClient(blobPath);
        try
        {
            var download = await blob.DownloadContentAsync(ct);
            return download.Value.Content.ToString();
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            return null;
        }
    }
}
