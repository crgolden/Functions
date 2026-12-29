namespace Functions.Curator.Jobs;

using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Functions.Curator.Enrichment;
using Functions.Curator.OpenCritic;
using Functions.Curator.Psn;
using Functions.Curator.Rawg;
using Microsoft.Azure.Functions.Worker;
using StackExchange.Redis;

public sealed class LeasedJobRunner
{
    public static readonly TimeSpan LeaseHeartbeatInterval = TimeSpan.FromSeconds(30);

    internal const string MalformedPayload = "malformed-payload";
    internal const string ProcessingFailed = "processing-failed";

    internal const string GenericMessage =
        "The job failed unexpectedly. If this keeps happening, contact support.";

    internal const string InterruptedEvent = "curator.job.interrupted";

    internal const string JobOutcomeSucceeded = "succeeded";
    internal const string JobOutcomeFailed = "failed";
    internal const string JobOutcomeContinued = "continued";
    internal const string JobOutcomeInterrupted = "interrupted";
    internal const string JobOutcomeStoodDown = "stood-down";
    internal const string JobOutcomeStaleDeadLettered = "stale-" + StaleRedeliveryDeadLettered;
    internal const string JobOutcomeStaleSettled = "stale-" + StaleRedeliverySettled;
    internal const string JobOutcomeTransientRetry = "transient-retry";

    private const int RateLimitStatusCode = 429;

    private const string StaleRedeliveryEvent = "curator.job.stale-redelivery";
    private const string StaleRedeliveryDeadLettered = "dead-lettered";
    private const string StaleRedeliverySettled = "settled";

    private const string MalformedPayloadEvent = "curator.job.malformed-payload";
    private const string StoodDownEvent = "curator.job.stood-down";
    private const string TransientFaultEvent = "curator.job.transient-fault";
    private const string SettleLockLostEvent = "curator.job.settle-lock-lost";

    private const string RateLimitMessage = "Enrichment provider rate limit reached. Try again later.";

    private const string PsnLinkExpiredMessage =
        "Your PlayStation Network link has expired or was rejected. Re-link your account and try again.";

    private const string PsnCredentialRejectedMessage =
        "The app's PlayStation credential was rejected; rotate the " + CuratorConfigurationKeys.PsnNpsso + " secret.";

    private const string TimeBudgetPausedMessage =
        "Paused to stay inside the job time budget. The rest of the refresh is already queued.";

    private const string DeadLetteredEvent = "curator.job.dead-lettered";
    private const string LeaseRenewalFailedEvent = "curator.job.lease-renewal-failed";
    private const string DispositionTagName = "disposition";
    private const string RunAlreadyFailedDescription = "run already failed";
    private const string ProviderPausedFormat = "Paused until {0} accepts requests again.";
    private const string KeyRejectedFormat = "Your {0} API key was rejected. Check that it's correct and try again.";

    private readonly JobRunsRepository _jobRuns;
    private readonly TimeSpan _heartbeatInterval;
    private readonly TimeProvider _timeProvider;
    private readonly Telemetry _telemetry;

    public LeasedJobRunner(
        JobRunsRepository jobRuns,
        Telemetry telemetry,
        TimeSpan? heartbeatInterval = null,
        TimeProvider? timeProvider = null)
    {
        _jobRuns = jobRuns;
        _telemetry = telemetry;
        _heartbeatInterval = heartbeatInterval ?? LeaseHeartbeatInterval;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public static JobFailure ClassifyJobError(Exception exception) => exception switch
    {
        ContinuationScheduledException { Provider: { } provider } => new JobFailure(
            JobErrorCodes.ProviderRateLimited, ProviderPausedMessage(provider)),
        ContinuationScheduledException => new JobFailure(
            JobErrorCodes.ProviderRateLimited, TimeBudgetPausedMessage),
        EnrichmentAuthException auth => new JobFailure(
            JobErrorCodes.ProviderKeyRejected, ProviderKeyRejectedMessage(auth.Provider)),
        RawgApiException { StatusCode: RateLimitStatusCode } => new JobFailure(
            JobErrorCodes.ProviderRateLimited, RateLimitMessage),
        OpenCriticApiException { StatusCode: RateLimitStatusCode } => new JobFailure(
            JobErrorCodes.ProviderRateLimited, RateLimitMessage),
        PsnAuthException { CredentialKind: PsnCredentialKind.AppNpsso } => new JobFailure(
            JobErrorCodes.PsnCredentialRejected, PsnCredentialRejectedMessage),
        PsnAuthException => new JobFailure(JobErrorCodes.PsnLinkExpired, PsnLinkExpiredMessage),
        _ => new JobFailure(JobErrorCodes.Unexpected, GenericMessage),
    };

    public static bool IsTransientFault(Exception exception) => exception switch
    {
        RedisConnectionException => true,
        RedisTimeoutException => true,
        DbException { IsTransient: true } => true,
        _ => false,
    };

    public static string FriendlyJobError(Exception exception) => ClassifyJobError(exception).Message;

    public async Task RunAsync<TMessage>(
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions actions,
        Func<TMessage, CancellationToken, Task<object?>> work,
        CancellationToken cancellationToken = default)
        where TMessage : ICuratorJobMessage
    {
        using var jobRun = _telemetry.StartJobRun(typeof(TMessage).Name);
        try
        {
            TMessage payload;
            try
            {
                payload = message.Body.ToObjectFromJson<TMessage>()
                    ?? throw new JsonException("body deserialized to null");
            }
            catch (JsonException exc)
            {
                Telemetry.Tracing.RecordHandledException(MalformedPayloadEvent, exc);
                Telemetry.Tracing.RecordJobOutcome(jobRun, MalformedPayload);
                await SettleAsync(actions, message, deadLetter: true, MalformedPayload, exc.Message);
                return;
            }

            var runId = payload.RunId;
            var expectedSeq = payload.Seq;

            Telemetry.Tracing.RecordJobIdentity(jobRun, runId, expectedSeq);

            if (!await _jobRuns.TryBeginDeliveryAsync(runId, expectedSeq, cancellationToken: cancellationToken))
            {
                var current = await _jobRuns.GetAsync(runId, cancellationToken);
                if (current is { Status: JobRunStatuses.Failed })
                {
                    _telemetry.StaleRedelivery(StaleRedeliveryDeadLettered);
                    Telemetry.Tracing.RecordJobOutcome(jobRun, JobOutcomeStaleDeadLettered);
                    Telemetry.Tracing.RecordEvent(StaleRedeliveryEvent, new ActivityTagsCollection
                    {
                        { Telemetry.Tracing.RunIdTagName, runId.ToString() },
                        { DispositionTagName, StaleRedeliveryDeadLettered },
                    });
                    await SettleAsync(
                        actions, message, deadLetter: true, ProcessingFailed, current.Error ?? RunAlreadyFailedDescription);
                    return;
                }

                _telemetry.StaleRedelivery(StaleRedeliverySettled);
                Telemetry.Tracing.RecordJobOutcome(jobRun, JobOutcomeStaleSettled);
                Telemetry.Tracing.RecordEvent(StaleRedeliveryEvent, new ActivityTagsCollection
                {
                    { Telemetry.Tracing.RunIdTagName, runId.ToString() },
                    { Telemetry.Tracing.RunSeqTagName, expectedSeq },
                    { DispositionTagName, StaleRedeliverySettled },
                });
                await SettleAsync(actions, message, deadLetter: false, reason: null, description: null);
                return;
            }

            using var heartbeatCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var heartbeat = HeartbeatAsync(runId, heartbeatCancellation.Token);
            try
            {
                object? resultSummary;
                try
                {
                    resultSummary = await work(payload, cancellationToken);
                }
                catch (ContinuationScheduledException)
                {
                    Telemetry.Tracing.RecordJobOutcome(jobRun, JobOutcomeContinued);
                    await SettleAsync(actions, message, deadLetter: false, reason: null, description: null);
                    return;
                }
                catch (JobRunStoodDownException exc)
                {
                    Telemetry.Tracing.RecordHandledException(StoodDownEvent, exc);
                    Telemetry.Tracing.RecordJobOutcome(jobRun, JobOutcomeStoodDown);
                    await SettleAsync(actions, message, deadLetter: false, reason: null, description: null);
                    return;
                }
                catch (Exception exc) when (IsTransientFault(exc))
                {
                    Telemetry.Tracing.RecordHandledException(TransientFaultEvent, exc);
                    if (!await _jobRuns.TryReleaseForRetryAsync(runId, cancellationToken))
                    {
                        Telemetry.Tracing.RecordJobOutcome(jobRun, JobOutcomeStoodDown);
                        await SettleAsync(actions, message, deadLetter: false, reason: null, description: null);
                        return;
                    }

                    _telemetry.TransientRetry(typeof(TMessage).Name);
                    Telemetry.Tracing.RecordJobOutcome(jobRun, JobOutcomeTransientRetry);
                    await AbandonAsync(actions, message);
                    return;
                }
                catch (Exception exc)
                {
                    Telemetry.Tracing.RecordHandledException(DeadLetteredEvent, exc);
                    var failure = ClassifyJobError(exc);
                    if (!await _jobRuns.TryMarkFailedAsync(runId, failure, cancellationToken))
                    {
                        Telemetry.Tracing.RecordJobOutcome(jobRun, JobOutcomeStoodDown);
                        await SettleAsync(actions, message, deadLetter: false, reason: null, description: null);
                        return;
                    }

                    Telemetry.Tracing.RecordJobOutcome(jobRun, JobOutcomeFailed, failure.ErrorCode);
                    await SettleAsync(
                        actions, message, deadLetter: true, failure.ErrorCode, failure.Message);
                    return;
                }

                var marked = await _jobRuns.TryMarkSucceededAsync(runId, resultSummary, cancellationToken);
                Telemetry.Tracing.RecordJobOutcome(jobRun, marked ? JobOutcomeSucceeded : JobOutcomeStoodDown);
                await SettleAsync(actions, message, deadLetter: false, reason: null, description: null);
            }
            finally
            {
                await heartbeatCancellation.CancelAsync();
                await heartbeat;
            }
        }
        catch (Exception exc)
        {
            Telemetry.Tracing.RecordHandledException(InterruptedEvent, exc);
            throw;
        }
        finally
        {
            Telemetry.Tracing.RecordJobOutcomeIfAbsent(jobRun, JobOutcomeInterrupted);
        }
    }

    private static string ProviderKeyRejectedMessage(EnrichmentProvider provider) =>
        string.Format(
            CultureInfo.InvariantCulture, KeyRejectedFormat, provider.ToWireName().ToUpperInvariant());

    private static string ProviderPausedMessage(string provider) =>
        string.Format(CultureInfo.InvariantCulture, ProviderPausedFormat, provider);

    private static Task SettleAsync(
        ServiceBusMessageActions actions,
        ServiceBusReceivedMessage message,
        bool deadLetter,
        string? reason,
        string? description) =>
        ServiceBusSettlement.SettleAsync(
            () => deadLetter
                ? actions.DeadLetterMessageAsync(
                    message, deadLetterReason: reason, deadLetterErrorDescription: description, cancellationToken: CancellationToken.None)
                : actions.CompleteMessageAsync(message, CancellationToken.None),
            SettleLockLostEvent);

    private static Task AbandonAsync(
        ServiceBusMessageActions actions,
        ServiceBusReceivedMessage message) =>
        ServiceBusSettlement.SettleAsync(
            () => actions.AbandonMessageAsync(message, cancellationToken: CancellationToken.None),
            SettleLockLostEvent);

    private async Task HeartbeatAsync(Guid runId, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_heartbeatInterval, _timeProvider, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                if (!await _jobRuns.RenewLeaseAsync(runId, cancellationToken: cancellationToken))
                {
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exc)
            {
                Telemetry.Tracing.RecordHandledException(LeaseRenewalFailedEvent, exc);
            }
        }
    }
}
