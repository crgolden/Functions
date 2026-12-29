namespace Functions.Churches.Extraction;

using System.ClientModel;
using System.Globalization;
using System.Net;
using System.Text.Json;
using AngleSharp;
using Azure.Messaging.ServiceBus;
using Functions.Extensions;
using Microsoft.Azure.Functions.Worker;
using OpenAI.Responses;
using Shared.Domain;

public class EnrichmentWorker
{
    internal const int MaxHtmlCharsParsed = 200_000;

    internal const int MaxPageTextCharsInPrompt = 12_000;

    internal const int PromptFrameCharsAllowance = 3_000;

    internal const int CharsPerTokenEstimate = 4;

    internal const int MaxOutputTokens = 3_000;

    internal const int EstimatedTokensPerRequest =
        ((MaxPageTextCharsInPrompt + PromptFrameCharsAllowance) / CharsPerTokenEstimate) + MaxOutputTokens;

    internal const int MaxThrottledAttempts = 5;

    internal const int MaxGateDeferrals = 12;

    internal const int MaxGateUnavailableDeliveries = 3;

    internal const int DefaultThrottleRetrySeconds = 60;

    internal const int MaxBackoffDoublings = 6;

    internal const string GateDeferralsProperty = "enrichment-gate-deferrals";

    internal const string ThrottledAttemptsProperty = "enrichment-throttled-attempts";

    internal const string RetryAfterHeader = "Retry-After";

    internal const string RetryAfterMillisecondsHeader = "retry-after-ms";

    internal const string GateUnavailableEvent = "enrichment.gate-unavailable";

    internal const string GateUnavailableDegradedEvent = "enrichment.gate-unavailable-degraded";

    internal const string GateSettleLockLostEvent = "enrichment.gate-settle-lock-lost";

    internal const string GateExhaustedEvent = "enrichment.gate-exhausted";
    internal const string RateGatedEvent = "enrichment.rate-gated";
    internal const string ThrottledEvent = "enrichment.throttled";
    internal const string RetryEvent = "enrichment.retry";
    internal const string DegradedEvent = "enrichment.degraded";
    internal const int MaxClientErrorDeliveries = 3;

    private const string NonContentElements = "script, style, noscript, template, svg";

    private const string DeferralLabel = "deferral";
    private const string AttemptLabel = "attempt";
    private const string DeliveryLabel = "delivery";
    private const int BackoffGrowthFactor = 2;
    private const int MillisecondsPerSecond = 1000;
    private const string NoOutputMessage = "OpenAI returned no output.";

    private const string PromptFormat = """
        Extract structured church information for the church below. The partial data was already
        extracted by an earlier pass and may be incomplete (missing city/state/zip, etc.) — use the
        page text as the primary source of truth to fill in whatever the partial data is missing,
        especially street/city/state/zip, which are required for this church to be locatable on a map.
        Return ONLY valid JSON with fields: canonicalName, street (the street address line, or null if the page has none), city, state, zip,
        worshipStyle (0=Unknown 1=Traditional 2=Contemporary 3=Blended 4=Charismatic 5=Liturgical),
        primaryLanguage, denomination (e.g. "Baptist", "Roman Catholic", "Non-denominational", or null if unknown),
        acceptsLGBTQ (true/false/null), wheelchairAccessible (true/false/null),
        hasNursery (true/false/null), hasYouthProgram (true/false/null),
        serviceSchedules (array of objects each having dayOfWeek 0=Sunday..6=Saturday, startTime "HH:mm" 24-hour, and description; empty array if none found),
        ministries (array of objects each having name and description for the church's ministries/programs; empty array if none found),
        campuses (array of objects each having name, street, city, state, zip for additional/satellite locations; empty array if single-site).
        Source URL: {0}
        Partial data: {1}
        Page text (may be truncated): {2}
        """;

    private readonly ResponsesClient _responsesClient;
    private readonly IOpenAIRateLimiter _rateLimiter;
    private readonly ChurchQueueSenders _senders;
    private readonly string _model;
    private readonly TimeProvider _timeProvider;
    private readonly Telemetry _telemetry;

    public EnrichmentWorker(
        ResponsesClient responsesClient,
        IOpenAIRateLimiter rateLimiter,
        ChurchQueueSenders senders,
        Microsoft.Extensions.Configuration.IConfiguration configuration,
        Telemetry telemetry,
        TimeProvider? timeProvider = null)
    {
        _responsesClient = responsesClient;
        _rateLimiter = rateLimiter;
        _senders = senders;
        _model = configuration.GetRequired<string>(ChurchSettingKeys.OpenAIModel);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _telemetry = telemetry;
    }

    [Function(nameof(EnrichmentWorker))]
    public async Task Run(
        [ServiceBusTrigger(ChurchQueueNames.EnrichmentRequests, Connection = TriggerSettings.ServiceBusConnection, AutoCompleteMessages = false)]
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions messageActions,
        CancellationToken cancellationToken = default)
    {
        var payload = message.ReadJsonPayloadOrNull<EnrichmentRequest>();
        if (payload is null)
        {
            await ServiceBusSettlement.DeadLetterAsync(messageActions, message, DeadLetterReasons.MalformedPayload);
            return;
        }

        var gateDeferrals = CountProperty(message, GateDeferralsProperty);
        double? secondsUntilGateRoom;
        try
        {
            secondsUntilGateRoom = await _rateLimiter.TryAcquireAsync(EstimatedTokensPerRequest);
        }
        catch (RateLimiterUnavailableException exception) when (message.DeliveryCount < MaxGateUnavailableDeliveries)
        {
            _telemetry.EnrichmentGateUnavailable((exception.InnerException ?? exception).GetType().Name);
            Telemetry.Tracing.RecordHandledException(GateUnavailableEvent, exception);
            await AbandonForRedeliveryAsync(messageActions, message);
            return;
        }
        catch (RateLimiterUnavailableException exception)
        {
            _telemetry.EnrichmentGateUnavailable((exception.InnerException ?? exception).GetType().Name);
            Telemetry.Tracing.RecordHandledException(GateUnavailableDegradedEvent, exception);
            await SendGeocodingRequestAsync(BuildFallbackEnriched(payload.Partial), payload, CancellationToken.None);
            await CompleteAfterDegradeAsync(messageActions, message);
            return;
        }

        if (secondsUntilGateRoom is not null && gateDeferrals >= MaxGateDeferrals)
        {
            Telemetry.Tracing.RecordHandledFailure(GateExhaustedEvent, $"{payload.Url} ({DeferralLabel} {gateDeferrals})");
            await SendGeocodingRequestAsync(BuildFallbackEnriched(payload.Partial), payload, cancellationToken);
            await ServiceBusSettlement.CompleteAsync(messageActions, message);
            return;
        }

        if (secondsUntilGateRoom is { } earliestSeconds)
        {
            Telemetry.Tracing.RecordHandledFailure(RateGatedEvent, $"{payload.Url} ({DeferralLabel} {gateDeferrals + 1})");
            await DeferAsync(message, GateDeferralsProperty, gateDeferrals + 1, DeferralDelaySeconds(earliestSeconds, gateDeferrals), cancellationToken);
            await ServiceBusSettlement.CompleteAsync(messageActions, message);
            return;
        }

        var prompt = BuildPrompt(payload);

        try
        {
            var options = new CreateResponseOptions(_model, [ResponseItem.CreateUserMessageItem(prompt)])
            {
                MaxOutputTokenCount = MaxOutputTokens,
                ReasoningOptions = new ResponseReasoningOptions { ReasoningEffortLevel = ResponseReasoningEffortLevel.Minimal },
            };
            var response = await _responsesClient.CreateResponseAsync(options, cancellationToken);
            var outputText = response?.Value?.GetOutputText()
                ?? throw new InvalidOperationException(NoOutputMessage);
            var enriched = TryParseEnrichment(outputText, payload.Partial);
            await SendGeocodingRequestAsync(enriched, payload, cancellationToken);
            await ServiceBusSettlement.CompleteAsync(messageActions, message);
        }
        catch (ClientResultException ex) when (ex.Status == (int)HttpStatusCode.TooManyRequests
                                               && CountProperty(message, ThrottledAttemptsProperty) < MaxThrottledAttempts)
        {
            var throttledAttempts = CountProperty(message, ThrottledAttemptsProperty) + 1;
            Telemetry.Tracing.RecordHandledFailure(ThrottledEvent, $"{payload.Url} ({AttemptLabel} {throttledAttempts})");
            await DeferAsync(message, ThrottledAttemptsProperty, throttledAttempts, DeferralDelaySeconds(RetryAfterSeconds(ex), throttledAttempts - 1), cancellationToken);
            await ServiceBusSettlement.CompleteAsync(messageActions, message);
        }
        catch (ClientResultException ex) when (ex.Status != (int)HttpStatusCode.TooManyRequests && message.DeliveryCount < MaxClientErrorDeliveries)
        {
            Telemetry.Tracing.RecordHandledFailure(RetryEvent, $"{ex.GetType().Name}: {payload.Url} ({DeliveryLabel} {message.DeliveryCount})");
            await ServiceBusSettlement.AbandonAsync(messageActions, message);
        }
        catch (ClientResultException ex)
        {
            Telemetry.Tracing.RecordHandledFailure(DegradedEvent, $"{ex.GetType().Name}: {payload.Url}");
            await SendGeocodingRequestAsync(BuildFallbackEnriched(payload.Partial), payload, cancellationToken);
            await ServiceBusSettlement.CompleteAsync(messageActions, message);
        }
    }

    internal static string BuildPrompt(EnrichmentRequest payload)
    {
        var partialJson = JsonSerializer.Serialize(payload.Partial);
        var pageContent = payload.PageText ?? ChurchDefaults.PageContentUnavailable;
        return string.Format(CultureInfo.InvariantCulture, PromptFormat, payload.Url, partialJson, pageContent);
    }

    internal static async Task<string> BuildPageContentAsync(string html)
    {
        using var context = BrowsingContext.New(Configuration.Default);
        var parsedHtml = html[..Math.Min(html.Length, MaxHtmlCharsParsed)];
        using var document = await context.OpenAsync(request => request.Content(parsedHtml));
        foreach (var element in document.QuerySelectorAll(NonContentElements))
        {
            element.Remove();
        }

        var text = string.Join(' ', (document.Body?.TextContent ?? document.DocumentElement.TextContent).Split(default(char[]), StringSplitOptions.RemoveEmptyEntries));
        return text[..Math.Min(text.Length, MaxPageTextCharsInPrompt)];
    }

    internal static double RetryAfterSeconds(ClientResultException exception)
    {
        if (exception.GetRawResponse() is not { } response)
        {
            return DefaultThrottleRetrySeconds;
        }

        if (response.Headers.TryGetValue(RetryAfterMillisecondsHeader, out var milliseconds)
            && double.TryParse(milliseconds, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsedMilliseconds))
        {
            return parsedMilliseconds / MillisecondsPerSecond;
        }

        if (response.Headers.TryGetValue(RetryAfterHeader, out var value)
            && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return seconds;
        }

        return DefaultThrottleRetrySeconds;
    }

    internal static double DeferralDelaySeconds(double earliestSeconds, int previousDeferrals) =>
        earliestSeconds
        + (Random.Shared.NextDouble() * RedisOpenAIRateLimiter.WindowSeconds * Math.Pow(BackoffGrowthFactor, Math.Min(previousDeferrals, MaxBackoffDoublings)));

    internal static IReadOnlyList<ChurchAttributeData> EnrichmentAttributes(EnrichedData enriched)
    {
        var attributes = new List<ChurchAttributeData>();
        if (!string.IsNullOrWhiteSpace(enriched.Denomination))
        {
            attributes.Add(new ChurchAttributeData(ChurchAttributeKeys.Denomination, enriched.Denomination, ChurchImportSources.Enrichment, ChurchImportConfidence.Enrichment));
        }

        if (enriched.WorshipStyle != 0)
        {
            attributes.Add(new ChurchAttributeData(ChurchAttributeKeys.WorshipStyle, enriched.WorshipStyle.ToString(CultureInfo.InvariantCulture), ChurchImportSources.Enrichment, ChurchImportConfidence.Enrichment));
        }

        return attributes;
    }

    internal static EnrichedData TryParseEnrichment(string json, EnrichmentPartialData partial)
    {
        try
        {
            var start = json.IndexOf('{', StringComparison.Ordinal);
            var end = json.LastIndexOf('}', StringComparison.Ordinal);
            if (start >= 0 && end > start)
            {
                var endInclusive = end + 1;
                json = json[start..endInclusive];
            }

            var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            static bool? GetBool(JsonElement el, string key)
            {
                if (!el.TryGetProperty(key, out var v))
                {
                    return null;
                }

                if (v.ValueKind == JsonValueKind.True)
                {
                    return true;
                }

                if (v.ValueKind == JsonValueKind.False)
                {
                    return false;
                }

                return null;
            }

            static int GetInt(JsonElement el, string key) =>
                el.TryGetProperty(key, out var v) && v.TryGetInt32(out var n) ? n : 0;

            return new EnrichedData(
                Normalizer.GetJsonString(root, EnrichmentResponseFields.CanonicalName) ?? partial.CanonicalName,
                Normalizer.GetJsonString(root, EnrichmentResponseFields.Street) ?? partial.Street,
                Normalizer.GetJsonString(root, EnrichmentResponseFields.City) ?? partial.City,
                Normalizer.GetJsonString(root, EnrichmentResponseFields.State) ?? partial.State,
                Normalizer.GetJsonString(root, EnrichmentResponseFields.Zip) ?? partial.Zip,
                GetInt(root, EnrichmentResponseFields.WorshipStyle),
                Normalizer.GetJsonString(root, EnrichmentResponseFields.PrimaryLanguage) ?? ChurchDefaults.PrimaryLanguage,
                GetBool(root, EnrichmentResponseFields.AcceptsLgbtq),
                GetBool(root, EnrichmentResponseFields.WheelchairAccessible),
                GetBool(root, EnrichmentResponseFields.HasNursery),
                GetBool(root, EnrichmentResponseFields.HasYouthProgram),
                Normalizer.GetJsonString(root, EnrichmentResponseFields.Denomination),
                ParseServiceSchedules(root),
                ParseMinistries(root),
                ParseCampuses(root));
        }
        catch
        {
            return BuildFallbackEnriched(partial);
        }
    }

    private static EnrichedData BuildFallbackEnriched(EnrichmentPartialData partial) =>
        new(partial.CanonicalName, partial.Street, partial.City, partial.State, partial.Zip, ChurchWorshipStyles.Unknown, ChurchDefaults.PrimaryLanguage, null, null, null, null, null, [], [], []);

    private static List<CampusData> ParseCampuses(JsonElement root)
    {
        var campuses = new List<CampusData>();
        if (!root.TryGetProperty(EnrichmentResponseFields.Campuses, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return campuses;
        }

        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = Normalizer.GetJsonString(element, EnrichmentResponseFields.Name);
            var city = Normalizer.GetJsonString(element, EnrichmentResponseFields.City);
            var state = Normalizer.GetJsonString(element, EnrichmentResponseFields.State);
            var zip = Normalizer.GetJsonString(element, EnrichmentResponseFields.Zip);
            if (name is null || city is null || state is null || zip is null)
            {
                continue;
            }

            campuses.Add(new CampusData(name, Normalizer.GetJsonString(element, EnrichmentResponseFields.Street), city, state, zip));
        }

        return campuses;
    }

    private static List<MinistryData> ParseMinistries(JsonElement root)
    {
        var ministries = new List<MinistryData>();
        if (!root.TryGetProperty(EnrichmentResponseFields.Ministries, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return ministries;
        }

        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = Normalizer.GetJsonString(element, EnrichmentResponseFields.Name);
            if (name is null)
            {
                continue;
            }

            ministries.Add(new MinistryData(name, Normalizer.GetJsonString(element, EnrichmentResponseFields.Description)));
        }

        return ministries;
    }

    private static List<ServiceScheduleData> ParseServiceSchedules(JsonElement root)
    {
        var schedules = new List<ServiceScheduleData>();
        if (!root.TryGetProperty(EnrichmentResponseFields.ServiceSchedules, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return schedules;
        }

        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var day = GetDayOfWeek(element);
            var start = Normalizer.GetJsonString(element, EnrichmentResponseFields.StartTime);
            if (day is null || start is null)
            {
                continue;
            }

            schedules.Add(new ServiceScheduleData(day.Value, start, Normalizer.GetJsonString(element, EnrichmentResponseFields.Description)));
        }

        return schedules;

        static byte? GetDayOfWeek(JsonElement el)
        {
            if (!el.TryGetProperty(EnrichmentResponseFields.DayOfWeek, out var v) || !v.TryGetInt32(out var n) || n is < 0 or > ServiceScheduleBuilder.MaxDayOfWeek)
            {
                return null;
            }

            return (byte)n;
        }
    }

    private static int CountProperty(ServiceBusReceivedMessage message, string name) =>
        message.ApplicationProperties.TryGetValue(name, out var value) && value is int count ? count : 0;

    private static Task AbandonForRedeliveryAsync(
        ServiceBusMessageActions messageActions,
        ServiceBusReceivedMessage message) =>
        ServiceBusSettlement.SettleAsync(
            () => messageActions.AbandonMessageAsync(message, cancellationToken: CancellationToken.None),
            GateSettleLockLostEvent);

    private static Task CompleteAfterDegradeAsync(
        ServiceBusMessageActions messageActions,
        ServiceBusReceivedMessage message) =>
        ServiceBusSettlement.SettleAsync(
            () => messageActions.CompleteMessageAsync(message, CancellationToken.None),
            GateSettleLockLostEvent);

    private async Task DeferAsync(
        ServiceBusReceivedMessage message,
        string counterProperty,
        int count,
        double delaySeconds,
        CancellationToken cancellationToken)
    {
        var deferred = new ServiceBusMessage(message.Body);
        foreach (var (key, value) in message.ApplicationProperties)
        {
            deferred.ApplicationProperties[key] = value;
        }

        deferred.ApplicationProperties[counterProperty] = count;
        await _senders
            .For(ChurchQueueNames.EnrichmentRequests)
            .ScheduleMessageAsync(deferred, _timeProvider.GetUtcNow().AddSeconds(delaySeconds), cancellationToken);
    }

    private async Task SendGeocodingRequestAsync(EnrichedData enriched, EnrichmentRequest payload, CancellationToken cancellationToken)
    {
        await _senders.For(ChurchQueueNames.GeocodingRequests).SendMessageAsync(
            new ServiceBusMessage(JsonSerializer.Serialize(new GeocodingRequest(
                payload.CrawlSourceId,
                enriched.CanonicalName,
                enriched.Street,
                enriched.City,
                enriched.State,
                enriched.Zip,
                PhoneNumber: null,
                Website: payload.Url,
                EmailAddress: null,
                enriched.WorshipStyle,
                enriched.PrimaryLanguage,
                enriched.AcceptsLGBTQ,
                enriched.WheelchairAccessible,
                enriched.HasNursery,
                enriched.HasYouthProgram,
                Confidence: ChurchImportConfidence.Enrichment,
                DenominationName: enriched.Denomination)
            {
                Attributes = EnrichmentAttributes(enriched),
                ServiceSchedules = enriched.ServiceSchedules,
                Ministries = enriched.Ministries,
                Campuses = enriched.Campuses,
            })),
            cancellationToken);
    }
}
