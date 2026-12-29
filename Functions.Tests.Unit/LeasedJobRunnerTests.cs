namespace Functions.Tests.Unit;

using System.Data;
using System.Diagnostics;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Functions.Curator;
using Functions.Curator.Enrichment;
using Functions.Curator.Jobs;
using Functions.Curator.Library;
using Functions.Curator.Psn;
using Functions.Tests.Unit.TestSupport;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Time.Testing;
using Moq;
using StackExchange.Redis;
using static Functions.Tests.Unit.LeasedJobRunnerFixtureConstants;
using static Shared.Testing.Generated;

[Trait("Category", "Unit")]
public sealed class LeasedJobRunnerTests
{
    private static readonly Guid RunId = Guid.NewGuid();

    private static readonly TimeSpan HeartbeatInterval = NewHeartbeatInterval();

    [Fact]
    public async Task RunAsync_WhenBodyIsNotJson_DeadLettersWithoutClaimingTheRun()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        var runner = NewRunner(dataSource);
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString(NewMalformedJson()));
        var actions = DeadLetteringActions(message, LeasedJobRunner.MalformedPayload);

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(message, actions.Object, NeverRuns, TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(dataSource.ExecutedCommands);
        actions.VerifyAll();
    }

    [Fact]
    public async Task RunAsync_WhenARequiredMemberIsMissing_DeadLettersWithoutClaimingTheRun()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        var runner = NewRunner(dataSource);
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString(JsonSyntaxFixtureConstants.EmptyObject));
        var actions = DeadLetteringActions(message, LeasedJobRunner.MalformedPayload);

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(message, actions.Object, NeverRuns, TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(dataSource.ExecutedCommands);
        actions.VerifyAll();
    }

    [Fact]
    public async Task RunAsync_ClaimsTheRunWithACompareAndSwapOnSeqAndLease()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = CompletingActions(message);

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(message, actions.Object, Succeeds, TestContext.Current.CancellationToken);

        // Assert
        var claimSql = dataSource.ExecutedCommands[0].ExecutedSql;
        Assert.Contains("UPDATE job_runs", claimSql, StringComparison.Ordinal);
        Assert.Contains("seq = @expected_seq", claimSql, StringComparison.Ordinal);
        Assert.Contains("status NOT IN ('succeeded', 'failed', 'cancelled')", claimSql, StringComparison.Ordinal);
        Assert.Contains("lease_expires_at <= now()", claimSql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_WhenSeqIsStale_SettlesWithoutReprocessing()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(null));
        dataSource.Enqueue(FakeDbCommand.WithReader(JobRunTable(JobRunStatuses.RateLimited, error: null)));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = CompletingActions(message);
        var ran = false;

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message,
            actions.Object,
            (_, _) =>
            {
                ran = true;
                return Task.FromResult<object?>(null);
            },
            TestContext.Current.CancellationToken);

        // Assert
        Assert.False(ran);
        actions.Verify(a => a.CompleteMessageAsync(message, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RunAsync_WhenStaleRedeliveryOfAFailedRun_DeadLettersSoItSurfacesInTheDlq()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(null));
        var priorFailureError = $"failure-{Guid.NewGuid():N}";
        dataSource.Enqueue(FakeDbCommand.WithReader(JobRunTable(JobRunStatuses.Failed, priorFailureError)));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = DeadLetteringActions(message, LeasedJobRunner.ProcessingFailed, priorFailureError);

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(message, actions.Object, NeverRuns, TestContext.Current.CancellationToken);

        // Assert
        actions.VerifyAll();
    }

    [Fact]
    public async Task RunAsync_WhenWorkSignalsRateLimitRetry_CompletesWithoutMarkingFailed()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = CompletingActions(message);
        var retryAfterSeconds = Generated.NewRetryAfterSeconds();

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message,
            actions.Object,
            (_, _) => throw ContinuationScheduledException.RateLimited(
                EnrichmentProviderNames.OpenCritic, retryAfterSeconds),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Single(dataSource.ExecutedCommands);
        actions.Verify(a => a.CompleteMessageAsync(message, It.IsAny<CancellationToken>()), Times.Once);
        actions.Verify(
            a => a.DeadLetterMessageAsync(
                It.IsAny<ServiceBusReceivedMessage>(),
                It.IsAny<Dictionary<string, object>?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task RunAsync_WhenWorkThrows_MarksFailedThenDeadLetters()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = DeadLetteringActions(message, JobErrorCodes.Unexpected, LeasedJobRunner.GenericMessage);
        var thrownFailure = Generated.NewErrorMessage();

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message,
            actions.Object,
            (_, _) => throw new InvalidOperationException(thrownFailure),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Contains("status = 'failed'", dataSource.ExecutedCommands[1].CapturedCommandText, StringComparison.Ordinal);
        Assert.Equal(JobErrorCodes.Unexpected, dataSource.ExecutedCommands[1].Parameters[CuratorSqlParameters.ErrorCode].Value);
        actions.VerifyAll();
    }

    [Fact]
    public async Task RunAsync_WhenWorkThrowsATransientFault_AbandonsForRedeliveryRatherThanDeadLettering()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = AbandoningActions(message);

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message,
            actions.Object,
            (_, _) => throw new RedisConnectionException(
                ConnectionFailureType.UnableToConnect, CommandFlags.None, NewErrorMessage(), null, CommandStatus.WaitingToBeSent),
            TestContext.Current.CancellationToken);

        // Assert
        actions.VerifyAll();
        actions.Verify(
            a => a.DeadLetterMessageAsync(
                It.IsAny<ServiceBusReceivedMessage>(),
                It.IsAny<Dictionary<string, object>?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task RunAsync_WhenWorkThrowsATransientFault_ClearsTheLeaseSoTheRedeliveryCanReclaimTheRun()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = AbandoningActions(message);

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message,
            actions.Object,
            (_, _) => throw new RedisTimeoutException(CommandFlags.None, NewErrorMessage(), CommandStatus.WaitingToBeSent),
            TestContext.Current.CancellationToken);

        // Assert
        var releaseSql = dataSource.ExecutedCommands[1].ExecutedSql;
        Assert.Contains("lease_expires_at = NULL", releaseSql, StringComparison.Ordinal);
        Assert.DoesNotContain("status = 'failed'", releaseSql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_WhenTheRunWasStoodDownDuringATransientFault_SettlesRatherThanAbandoningForever()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(null));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = CompletingActions(message);

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message,
            actions.Object,
            (_, _) => throw new RedisConnectionException(
                ConnectionFailureType.UnableToConnect, CommandFlags.None, NewErrorMessage(), null, CommandStatus.WaitingToBeSent),
            TestContext.Current.CancellationToken);

        // Assert
        actions.Verify(a => a.CompleteMessageAsync(message, It.IsAny<CancellationToken>()), Times.Once);
        actions.Verify(
            a => a.AbandonMessageAsync(
                It.IsAny<ServiceBusReceivedMessage>(),
                It.IsAny<Dictionary<string, object>?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task RunAsync_WhenWorkThrowsATransientFault_TagsTheOutcomeTransientRetry()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message,
            AbandoningActions(message).Object,
            (_, _) => throw new RedisConnectionException(
                ConnectionFailureType.UnableToConnect, CommandFlags.None, NewErrorMessage(), null, CommandStatus.WaitingToBeSent),
            TestContext.Current.CancellationToken);

        // Assert
        var activity = Assert.Single(captured);
        Assert.Equal(LeasedJobRunner.JobOutcomeTransientRetry, activity.GetTagItem(Telemetry.Tracing.JobOutcomeTagName));
        Assert.Null(activity.GetTagItem(Telemetry.Tracing.ErrorCodeTagName));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IsTransientFault_FollowsTheProvidersOwnTransientFlagRatherThanTheExceptionType(bool isTransient)
    {
        // Act
        var classified = LeasedJobRunner.IsTransientFault(new FakeDbException(isTransient));

        // Assert
        Assert.Equal(isTransient, classified);
    }

    [Fact]
    public void ClassifyJobError_ReportsARejectedAppCredentialAsItsOwnCode_NotAsAnExpiredUserLink()
    {
        // Arrange
        var rejectedAppCredential = new PsnAuthException(Generated.NewRejectionMessage())
        {
            CredentialKind = PsnCredentialKind.AppNpsso,
        };

        // Act
        var failure = LeasedJobRunner.ClassifyJobError(rejectedAppCredential);

        // Assert
        Assert.Equal(JobErrorCodes.PsnCredentialRejected, failure.ErrorCode);
        Assert.Contains(CuratorConfigurationKeys.PsnNpsso, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PsnCredentialKind.UserLink)]
    [InlineData(null)]
    public void ClassifyJobError_KeepsAUserLinkRejection_AndAnUnattributedOne_OnTheExpiredLinkCode(PsnCredentialKind? kind)
    {
        // Arrange
        var rejection = new PsnAuthException(Generated.NewRejectionMessage()) { CredentialKind = kind };

        // Act
        var failure = LeasedJobRunner.ClassifyJobError(rejection);

        // Assert
        Assert.Equal(JobErrorCodes.PsnLinkExpired, failure.ErrorCode);
    }

    [Fact]
    public void IsTransientFault_RejectsThePermanentFailuresThatMustStillDeadLetter()
    {
        // Arrange
        Exception[] permanentFailures =
        [
            new InvalidOperationException("a bug"),
            new PsnAuthException("link expired"),
            new JsonException("malformed"),
        ];

        // Act
        var transient = permanentFailures.Select(LeasedJobRunner.IsTransientFault);

        // Assert
        Assert.Equal([false, false, false], transient);
    }

    [Fact]
    public async Task RunAsync_WhenTheRunWasCancelledWhileTheWorkRan_LeavesTheCancelledOutcomeAndSettles()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(null));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = CompletingActions(message);

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(message, actions.Object, Succeeds, TestContext.Current.CancellationToken);

        // Assert
        Assert.Contains("AND status = 'running'", dataSource.ExecutedCommands[1].ExecutedSql, StringComparison.Ordinal);
        actions.Verify(a => a.CompleteMessageAsync(message, It.IsAny<CancellationToken>()), Times.Once);
        actions.Verify(
            a => a.DeadLetterMessageAsync(
                It.IsAny<ServiceBusReceivedMessage>(),
                It.IsAny<Dictionary<string, object>?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task RunAsync_WhenWorkThrowsAfterTheRunWasCancelled_SettlesRatherThanDeadLetteringAStandDown()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(null));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = CompletingActions(message);

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message,
            actions.Object,
            (_, _) => throw new InvalidOperationException(Generated.NewErrorMessage()),
            TestContext.Current.CancellationToken);

        // Assert
        actions.Verify(a => a.CompleteMessageAsync(message, It.IsAny<CancellationToken>()), Times.Once);
        actions.Verify(
            a => a.DeadLetterMessageAsync(
                It.IsAny<ServiceBusReceivedMessage>(),
                It.IsAny<Dictionary<string, object>?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task RunAsync_WhenLockIsLostWhileSettling_SwallowsItBecauseTheStatusWriteAlreadyCommitted()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = new Mock<ServiceBusMessageActions>(MockBehavior.Strict);
        actions
            .Setup(a => a.CompleteMessageAsync(message, It.IsAny<CancellationToken>()))
            .ThrowsAsync(HostSettlementFaults.LockLost());

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(message, actions.Object, Succeeds, TestContext.Current.CancellationToken);

        // Assert
        Assert.Contains("status = 'succeeded'", dataSource.ExecutedCommands[1].CapturedCommandText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_WhenSettlingFailsForAnyOtherReason_LetsItEscape_SoARealBrokerFaultIsNotSwallowed()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var brokerFault = HostSettlementFaults.Wrapping(ServiceBusFailureReason.ServiceCommunicationProblem);
        var actions = new Mock<ServiceBusMessageActions>(MockBehavior.Strict);
        actions
            .Setup(a => a.CompleteMessageAsync(message, It.IsAny<CancellationToken>()))
            .ThrowsAsync(brokerFault);

        // Act
        var exception = await Record.ExceptionAsync(
            () => runner.RunAsync<EnrichmentRunMessage>(message, actions.Object, Succeeds, TestContext.Current.CancellationToken));

        // Assert
        Assert.Same(brokerFault, exception);
    }

    [Fact]
    public async Task RunAsync_RenewsTheLeaseWhileTheWorkRuns()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var timeProvider = new FakeTimeProvider();
        var runner = new LeasedJobRunner(
            new JobRunsRepository(dataSource), TelemetryHarness.Shared.Telemetry, HeartbeatInterval, timeProvider);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = CompletingActions(message);
        var renewed = dataSource.WhenExecuted(LeaseRenewal);

        // Act
        var run = runner.RunAsync(
            message, actions.Object, Work(renewed), TestContext.Current.CancellationToken);
        timeProvider.Advance(HeartbeatInterval);
        await renewed;
        await run;

        // Assert
        Assert.Contains(
            dataSource.ExecutedCommands,
            cmd => cmd.ExecutedSql.Contains(LeaseRenewal, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_GivesTheHeartbeatItsOwnConnectionRatherThanSharingOneWithTheTerminalWrite()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var timeProvider = new FakeTimeProvider();
        var runner = new LeasedJobRunner(
            new JobRunsRepository(dataSource), TelemetryHarness.Shared.Telemetry, HeartbeatInterval, timeProvider);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = CompletingActions(message);
        var renewed = dataSource.WhenExecuted(LeaseRenewal);

        // Act
        var run = runner.RunAsync(
            message, actions.Object, Work(renewed), TestContext.Current.CancellationToken);
        timeProvider.Advance(HeartbeatInterval);
        await renewed;
        await run;

        // Assert
        Assert.Equal(dataSource.ExecutedCommands.Count, dataSource.ConnectionsCreated);
        Assert.All(dataSource.Connections, connection => Assert.Equal(ConnectionState.Closed, connection.State));
    }

    [Fact]
    public async Task RunAsync_WhenBodyIsNotJson_StillEmitsASpanSoTheDeadLetterIsNotInvisible()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var runner = NewRunner(new FakeDbDataSource());
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString(NewMalformedJson()));

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message, DeadLetteringActions(message, LeasedJobRunner.MalformedPayload).Object, NeverRuns, TestContext.Current.CancellationToken);

        // Assert
        Assert.Single(captured);
    }

    [Fact]
    public async Task RunAsync_WhenBodyIsNotJson_TagsTheOutcomeMalformedPayload()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var runner = NewRunner(new FakeDbDataSource());
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString(NewMalformedJson()));

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message, DeadLetteringActions(message, LeasedJobRunner.MalformedPayload).Object, NeverRuns, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(LeasedJobRunner.MalformedPayload, OutcomeOf(captured));
    }

    [Fact]
    public async Task RunAsync_WhenBodyIsNotJson_LeavesTheRunIdUntaggedBecauseTheBodyNeverYieldedOne()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var runner = NewRunner(new FakeDbDataSource());
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString(NewMalformedJson()));

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message, DeadLetteringActions(message, LeasedJobRunner.MalformedPayload).Object, NeverRuns, TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(Assert.Single(captured).GetTagItem(Telemetry.Tracing.RunIdTagName));
    }

    [Fact]
    public async Task RunAsync_WhenTheRunIdIsNotAGuid_DeadLettersItAsMalformedWithoutTouchingTheDatabase()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        var runner = NewRunner(dataSource);
        var runIdThatIsNotAGuid = Generated.NewFieldValue();
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString(JsonSerializer.Serialize(new { run_id = runIdThatIsNotAGuid, seq = NewJobRunSeq() })));

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message, DeadLetteringActions(message, LeasedJobRunner.MalformedPayload).Object, NeverRuns, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(LeasedJobRunner.MalformedPayload, OutcomeOf(captured));
        Assert.Empty(dataSource.ExecutedCommands);
    }

    [Fact]
    public async Task RunAsync_WhenALibraryRefreshIdentitySubIsNotAGuid_DeadLettersItAsMalformedWithoutTouchingTheDatabase()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        var runner = NewRunner(dataSource);
        var identitySubThatIsNotAGuid = Generated.NewFieldValue();
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString(JsonSerializer.Serialize(
                new { run_id = RunId, identity_sub = identitySubThatIsNotAGuid, seq = NewJobRunSeq() })));

        // Act
        await runner.RunAsync<LibraryRefreshMessage>(
            message, DeadLetteringActions(message, LeasedJobRunner.MalformedPayload).Object, NeverRunsARefresh, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(LeasedJobRunner.MalformedPayload, OutcomeOf(captured));
        Assert.Empty(dataSource.ExecutedCommands);
    }

    [Fact]
    public async Task RunAsync_WhenAContinuationGameIdIsNotAGuid_DeadLettersItAsMalformedWithoutTouchingTheDatabase()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        var runner = NewRunner(dataSource);
        var gameIdThatIsNotAGuid = Generated.NewFieldValue();
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString(JsonSerializer.Serialize(new
            {
                run_id = RunId,
                identity_sub = NewIdentitySub(),
                remaining_game_ids = new[] { gameIdThatIsNotAGuid },
                retry_after_seconds = NewRetryAfterSeconds(),
                seq = NewJobRunSeq(),
            })));

        // Act
        await runner.RunAsync<LibraryRefreshContinuationMessage>(
            message, DeadLetteringActions(message, LeasedJobRunner.MalformedPayload).Object, NeverRunsAContinuation, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(LeasedJobRunner.MalformedPayload, OutcomeOf(captured));
        Assert.Empty(dataSource.ExecutedCommands);
    }

    [Fact]
    public async Task RunAsync_WhenWorkSucceeds_TagsTheOutcomeSucceeded()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message, CompletingActions(message).Object, Succeeds, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(LeasedJobRunner.JobOutcomeSucceeded, OutcomeOf(captured));
    }

    [Fact]
    public async Task RunAsync_WhenTheRunIdIsKnown_TagsItOnTheSpan()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message, CompletingActions(message).Object, Succeeds, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(RunId.ToString(), Assert.Single(captured).GetTagItem(Telemetry.Tracing.RunIdTagName));
    }

    [Fact]
    public async Task RunAsync_WhenTheSeqIsKnown_TagsItOnTheSpan()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var runner = NewRunner(dataSource);
        var seq = NewJobRunSeq();
        var message = MessageFor(RunId, seq);

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message, CompletingActions(message).Object, Succeeds, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(seq, Assert.Single(captured).GetTagItem(Telemetry.Tracing.RunSeqTagName));
    }

    [Fact]
    public async Task RunAsync_WhenWorkThrows_TagsTheOutcomeFailed()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = DeadLetteringActions(message, JobErrorCodes.Unexpected, LeasedJobRunner.GenericMessage);

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message,
            actions.Object,
            (_, _) => throw new InvalidOperationException(Generated.NewErrorMessage()),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(LeasedJobRunner.JobOutcomeFailed, OutcomeOf(captured));
    }

    [Fact]
    public async Task RunAsync_WhenWorkThrows_TagsTheErrorCodeAlongsideTheOutcome()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = DeadLetteringActions(message, JobErrorCodes.Unexpected, LeasedJobRunner.GenericMessage);

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message,
            actions.Object,
            (_, _) => throw new InvalidOperationException(Generated.NewErrorMessage()),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            JobErrorCodes.Unexpected,
            Assert.Single(captured).GetTagItem(Telemetry.Tracing.ErrorCodeTagName));
    }

    [Fact]
    public async Task RunAsync_WhenWorkSignalsRateLimitRetry_TagsTheOutcomeContinued()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var retryAfterSeconds = Generated.NewRetryAfterSeconds();

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message,
            CompletingActions(message).Object,
            (_, _) => throw ContinuationScheduledException.RateLimited(
                EnrichmentProviderNames.OpenCritic, retryAfterSeconds),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(LeasedJobRunner.JobOutcomeContinued, OutcomeOf(captured));
    }

    [Fact]
    public async Task RunAsync_WhenSeqIsStale_TagsAnOutcomeThatCannotBeConfusedWithAnOrdinarySettle()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(null));
        dataSource.Enqueue(FakeDbCommand.WithReader(JobRunTable(JobRunStatuses.RateLimited, error: null)));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message, CompletingActions(message).Object, NeverRuns, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(LeasedJobRunner.JobOutcomeStaleSettled, OutcomeOf(captured));
    }

    [Fact]
    public async Task RunAsync_WhenStaleRedeliveryOfAFailedRun_TagsAnOutcomeThatCannotBeConfusedWithAFailedRun()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(null));
        var priorFailureError = $"failure-{Guid.NewGuid():N}";
        dataSource.Enqueue(FakeDbCommand.WithReader(JobRunTable(JobRunStatuses.Failed, priorFailureError)));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = DeadLetteringActions(message, LeasedJobRunner.ProcessingFailed, priorFailureError);

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(
            message, actions.Object, NeverRuns, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(LeasedJobRunner.JobOutcomeStaleDeadLettered, OutcomeOf(captured));
    }

    [Fact]
    public async Task RunAsync_WhenTheRunWasCancelledWhileTheWorkRan_TagsTheOutcomeStoodDownRatherThanSucceeded()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(null));
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = CompletingActions(message);

        // Act
        await runner.RunAsync<EnrichmentRunMessage>(message, actions.Object, Succeeds, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(LeasedJobRunner.JobOutcomeStoodDown, OutcomeOf(captured));
    }

    [Fact]
    public async Task RunAsync_WhenTheTerminalWriteThrows_TagsTheOutcomeInterruptedRatherThanLeavingItBlank()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.ThatThrowsOnExecute());
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = new Mock<ServiceBusMessageActions>(MockBehavior.Strict);

        // Act
        _ = await Record.ExceptionAsync(() => runner.RunAsync<EnrichmentRunMessage>(
            message, actions.Object, Succeeds, TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(LeasedJobRunner.JobOutcomeInterrupted, OutcomeOf(captured));
    }

    [Fact]
    public async Task RunAsync_WhenTheTerminalWriteThrows_RecordsWhyOnTheSpanBeforeItIsDisposed()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.ThatThrowsOnExecute());
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = new Mock<ServiceBusMessageActions>(MockBehavior.Strict);

        // Act
        _ = await Record.ExceptionAsync(() => runner.RunAsync<EnrichmentRunMessage>(
            message, actions.Object, Succeeds, TestContext.Current.CancellationToken));

        // Assert
        Assert.Contains(
            Assert.Single(captured).Events,
            e => string.Equals(e.Name, LeasedJobRunner.InterruptedEvent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_WhenTheTerminalWriteThrows_DoesNotClaimTheRunSucceeded()
    {
        // Arrange
        var captured = new List<Activity>();
        using var listener = CaptureJobRunSpans(captured);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(RunId));
        dataSource.Enqueue(FakeDbCommand.ThatThrowsOnExecute());
        var runner = NewRunner(dataSource);
        var message = MessageFor(RunId, NewJobRunSeq());
        var actions = new Mock<ServiceBusMessageActions>(MockBehavior.Strict);

        // Act
        _ = await Record.ExceptionAsync(() => runner.RunAsync<EnrichmentRunMessage>(
            message, actions.Object, Succeeds, TestContext.Current.CancellationToken));

        // Assert
        Assert.NotEqual(LeasedJobRunner.JobOutcomeSucceeded, OutcomeOf(captured));
    }

    [Fact]
    public void JobOutcomeTags_KeepTheSpellingsTheTraceQueriesAndTheEventNameFilterOn()
    {
        // Arrange
        string[] expected =
        [
            "succeeded",
            "failed",
            "continued",
            "interrupted",
            "stood-down",
            "stale-dead-lettered",
            "stale-settled",
            "transient-retry",
            "curator.job.interrupted",
        ];

        // Act
        string[] actual =
        [
            LeasedJobRunner.JobOutcomeSucceeded,
            LeasedJobRunner.JobOutcomeFailed,
            LeasedJobRunner.JobOutcomeContinued,
            LeasedJobRunner.JobOutcomeInterrupted,
            LeasedJobRunner.JobOutcomeStoodDown,
            LeasedJobRunner.JobOutcomeStaleDeadLettered,
            LeasedJobRunner.JobOutcomeStaleSettled,
            LeasedJobRunner.JobOutcomeTransientRetry,
            LeasedJobRunner.InterruptedEvent,
        ];

        // Assert
        Assert.Equal(expected, actual);
    }

    private static string? OutcomeOf(List<Activity> captured) =>
        Assert.Single(captured).GetTagItem(Telemetry.Tracing.JobOutcomeTagName)?.ToString();

    private static ActivityListener CaptureJobRunSpans(List<Activity> captured)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => string.Equals(source.Name, nameof(Functions), StringComparison.Ordinal),
            Sample = (ref _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (string.Equals(activity.OperationName, Telemetry.Tracing.JobRunSpanName, StringComparison.Ordinal))
                {
                    captured.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static Func<EnrichmentRunMessage, CancellationToken, Task<object?>> Work(Task heldUntil) =>
        async (_, _) =>
        {
            await heldUntil;
            return null;
        };

    private static LeasedJobRunner NewRunner(FakeDbDataSource dataSource) =>
        new(new JobRunsRepository(dataSource), TelemetryHarness.Shared.Telemetry, NewHeartbeatInterval(), new FakeTimeProvider());

    private static Task<object?> NeverRuns(EnrichmentRunMessage payload, CancellationToken token) =>
        throw new InvalidOperationException("handler must not run");

    private static Task<object?> NeverRunsARefresh(LibraryRefreshMessage payload, CancellationToken token) =>
        throw new InvalidOperationException("handler must not run");

    private static Task<object?> NeverRunsAContinuation(LibraryRefreshContinuationMessage payload, CancellationToken token) =>
        throw new InvalidOperationException("handler must not run");

    private static Task<object?> Succeeds(EnrichmentRunMessage payload, CancellationToken token) =>
        Task.FromResult<object?>(null);

    private static ServiceBusReceivedMessage MessageFor(Guid runId, int seq) =>
        ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString(JsonSerializer.Serialize(new { run_id = runId, seq })));

    private static Mock<ServiceBusMessageActions> CompletingActions(ServiceBusReceivedMessage message)
    {
        var actions = new Mock<ServiceBusMessageActions>(MockBehavior.Strict);
        actions.Setup(a => a.CompleteMessageAsync(message, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        return actions;
    }

    private static Mock<ServiceBusMessageActions> AbandoningActions(ServiceBusReceivedMessage message)
    {
        var actions = new Mock<ServiceBusMessageActions>(MockBehavior.Strict);
        actions
            .Setup(a => a.AbandonMessageAsync(
                message,
                It.IsAny<Dictionary<string, object>?>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        return actions;
    }

    private static Mock<ServiceBusMessageActions> DeadLetteringActions(
        ServiceBusReceivedMessage message, string reason)
    {
        var actions = new Mock<ServiceBusMessageActions>(MockBehavior.Strict);
        actions
            .Setup(a => a.DeadLetterMessageAsync(
                message,
                It.IsAny<Dictionary<string, object>>(),
                reason,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        return actions;
    }

    private static Mock<ServiceBusMessageActions> DeadLetteringActions(
        ServiceBusReceivedMessage message, string reason, string description)
    {
        var actions = new Mock<ServiceBusMessageActions>(MockBehavior.Strict);
        actions
            .Setup(a => a.DeadLetterMessageAsync(
                message,
                It.IsAny<Dictionary<string, object>>(),
                reason,
                description,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        return actions;
    }

    private static DataTable JobRunTable(string status, string? error)
    {
        var table = FakeResultSet.WithColumns(
            typeof(Guid),
            typeof(string),
            typeof(Guid),
            typeof(string),
            typeof(string),
            typeof(int),
            typeof(string));
        table.Rows.Add(RunId, JobRunKinds.Enrichment, DBNull.Value, status, (object?)error ?? DBNull.Value, Generated.NewJobRunSeq(), DBNull.Value);
        return table;
    }
}
