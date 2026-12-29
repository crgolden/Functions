namespace Functions.Tests.Unit;

using System.Runtime.CompilerServices;
using Functions.Churches.Extraction;
using Functions.Tests.Unit.TestSupport;
using Microsoft.Extensions.Time.Testing;
using Moq;
using StackExchange.Redis;

[Trait("Category", "Unit")]
public sealed class RedisOpenAIRateLimiterTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
    private static readonly double Seconds = Now.ToUnixTimeMilliseconds() / (double)TimeSpan.MillisecondsPerSecond;

    private readonly Mock<IDatabase> _databaseMock = new(MockBehavior.Strict);
    private readonly Mock<ITransaction> _transactionMock = new(MockBehavior.Strict);
    private readonly FakeTimeProvider _timeProvider = new(Now);

    [Fact]
    public void TheKey_IsTheOneEveryChurchesInstanceShares()
    {
        // Act
        var rateLimitKey = RedisOpenAIRateLimiter.Key;

        // Assert
        Assert.Equal("churches:openai:ratelimit", rateLimitKey);
    }

    [Fact]
    public void TheDefaultBudget_IsTheAzureOpenAIDeploymentsPerMinuteRateLimit()
    {
        // Act
        int[] budget = [RedisOpenAIRateLimiter.DeploymentRequestsPerMinute, RedisOpenAIRateLimiter.DeploymentTokensPerMinute];

        // Assert
        Assert.Equal([200, 200_000], budget);
    }

    [Fact]
    public void TheWindow_IsTheMinuteAzureOpenAICountsItsLimitsOver()
    {
        // Act
        var window = RedisOpenAIRateLimiter.WindowSeconds;

        // Assert
        Assert.Equal(60d, window);
    }

    [Fact]
    public void TokensOf_ReadsBackTheEstimateAMemberWasRecordedWith()
    {
        // Arrange
        var estimatedTokens = Generated.NewSmallTokenEstimate();
        var callId = Generated.NewOpenAICallId();

        // Act
        var tokens = RedisOpenAIRateLimiter.TokensOf(RedisOpenAIRateLimiter.Member(callId, estimatedTokens));

        // Assert
        Assert.Equal(estimatedTokens, tokens);
    }

    [Fact]
    public async Task TryAcquireAsync_RecordsTheCallWithItsEstimateAndRefreshesTheTtl_WhenTheWindowHasRoom()
    {
        // Arrange
        var maxTokens = Random.Shared.Next(1_000, 100_000);
        var recordedTokens = Random.Shared.Next(maxTokens - 1) + 1;
        var estimatedTokens = maxTokens - recordedTokens;
        var secondsSinceTheRecordedCall = Generated.NewSecondsAgoInsideAMinuteWindow();
        StubTrim();
        StubEntries(Entry(recordedTokens, Seconds - secondsSinceTheRecordedCall));
        var member = RedisValue.Null;
        var score = double.NaN;
        StubTransaction((m, s) => (member, score) = (m, s), admitted: true);

        // Act
        var wait = await Limiter(Generated.NewRateLimitMaxRequests(), maxTokens).TryAcquireAsync(estimatedTokens);

        // Assert
        Assert.Null(wait);
        Assert.Equal(estimatedTokens, RedisOpenAIRateLimiter.TokensOf(member));
        Assert.Equal(Seconds, score);
        _transactionMock.Verify(t => t.AddCondition(It.IsAny<Condition>()), Times.Once);
        _transactionMock.Verify(
            t => t.KeyExpireAsync(RedisOpenAIRateLimiter.Key, TimeSpan.FromSeconds(RedisOpenAIRateLimiter.WindowSeconds + RedisOpenAIRateLimiter.TtlMarginSeconds), ExpireWhen.Always, CommandFlags.None),
            Times.Once);
    }

    [Fact]
    public async Task TryAcquireAsync_ReportsTheGateUnavailable_WhenTheConnectionFails()
    {
        // Arrange
        var faultMessage = Generated.NewErrorMessage();
        var connectionFault = new RedisConnectionException(
            ConnectionFailureType.UnableToConnect, CommandFlags.None, faultMessage, null, CommandStatus.WaitingToBeSent);
        TheWindowTrimThrows(connectionFault);
        var tokenEstimate = Generated.NewSmallTokenEstimate();

        // Act
        var exception = await Record.ExceptionAsync(() => DeploymentSizedLimiter().TryAcquireAsync(tokenEstimate));

        // Assert
        AssertTheGateWasReportedUnavailable(exception, connectionFault);
    }

    [Fact]
    public async Task TryAcquireAsync_ReportsTheGateUnavailable_WhenACommandTimesOut()
    {
        // Arrange
        var faultMessage = Generated.NewErrorMessage();
        var timeoutFault = new RedisTimeoutException(CommandFlags.None, faultMessage, CommandStatus.WaitingToBeSent);
        TheWindowTrimThrows(timeoutFault);
        var tokenEstimate = Generated.NewSmallTokenEstimate();

        // Act
        var exception = await Record.ExceptionAsync(() => DeploymentSizedLimiter().TryAcquireAsync(tokenEstimate));

        // Assert
        AssertTheGateWasReportedUnavailable(exception, timeoutFault);
    }

    [Fact]
    public async Task TryAcquireAsync_ReportsTheGateUnavailable_WhenTheSocketFails()
    {
        // Arrange
        var faultMessage = Generated.NewErrorMessage();
        var socketFault = new IOException(faultMessage);
        TheWindowTrimThrows(socketFault);
        var tokenEstimate = Generated.NewSmallTokenEstimate();

        // Act
        var exception = await Record.ExceptionAsync(() => DeploymentSizedLimiter().TryAcquireAsync(tokenEstimate));

        // Assert
        AssertTheGateWasReportedUnavailable(exception, socketFault);
    }

    [Fact]
    public async Task TryAcquireAsync_ReportsTheGateUnavailable_WhenTheCommandIsCancelled()
    {
        // Arrange
        var faultMessage = Generated.NewErrorMessage();
        var cancellationFault = new TaskCanceledException(faultMessage);
        TheWindowTrimThrows(cancellationFault);
        var tokenEstimate = Generated.NewSmallTokenEstimate();

        // Act
        var exception = await Record.ExceptionAsync(() => DeploymentSizedLimiter().TryAcquireAsync(tokenEstimate));

        // Assert
        AssertTheGateWasReportedUnavailable(exception, cancellationFault);
    }

    [Fact]
    public async Task TryAcquireAsync_LetsANonTransportFaultEscapeUntranslated_SoAGenuineBugIsNotRedeliveredForever()
    {
        // Arrange
        var programmingError = new InvalidOperationException(Generated.NewErrorMessage());
        _databaseMock
            .Setup(d => d.SortedSetRemoveRangeByScoreAsync(RedisOpenAIRateLimiter.Key, RedisFixtureConstants.LowestScore, Seconds - RedisOpenAIRateLimiter.WindowSeconds, Exclude.None, CommandFlags.None))
            .ThrowsAsync(programmingError);

        // Act
        var exception = await Record.ExceptionAsync(() =>
            Limiter(RedisOpenAIRateLimiter.DeploymentRequestsPerMinute, RedisOpenAIRateLimiter.DeploymentTokensPerMinute)
                .TryAcquireAsync(Generated.NewSmallTokenEstimate()));

        // Assert
        Assert.Same(programmingError, exception);
    }

    [Fact]
    public async Task TryAcquireAsync_WaitsBriefly_WhenAnotherInstanceChangedTheWindowBetweenTheReadAndTheWrite()
    {
        // Arrange
        var estimatedTokens = Generated.NewSmallTokenEstimate();
        StubTrim();
        StubEntries();
        StubTransaction((_, _) => { }, admitted: false);

        // Act
        var wait = await Limiter(Generated.NewRateLimitMaxRequests(), RedisOpenAIRateLimiter.DeploymentTokensPerMinute)
            .TryAcquireAsync(estimatedTokens);

        // Assert
        Assert.Equal(RedisOpenAIRateLimiter.MinSecondsBetweenCalls, wait);
    }

    [Fact]
    public async Task TryAcquireAsync_WaitsUntilEnoughTokensLeaveTheWindow_AndRecordsNothing_WhenTheTokenBudgetIsSpent()
    {
        // Arrange
        var maxTokens = Random.Shared.Next(1_000, 100_000);
        var oldestTokens = Random.Shared.Next(maxTokens - 1) + 1;
        var secondsUntilTheOldestLeaves = Generated.NewSecondsUntilTheWindowHasRoom();
        var secondsUntilTheNewestLeaves = secondsUntilTheOldestLeaves + Generated.NewSecondsUntilTheWindowHasRoom();
        StubTrim();
        StubEntries(
            Entry(oldestTokens, Seconds - (RedisOpenAIRateLimiter.WindowSeconds - secondsUntilTheOldestLeaves)),
            Entry(maxTokens - oldestTokens, Seconds - (RedisOpenAIRateLimiter.WindowSeconds - secondsUntilTheNewestLeaves)));

        // Act
        var wait = await Limiter(RedisOpenAIRateLimiter.DeploymentRequestsPerMinute, maxTokens)
            .TryAcquireAsync(oldestTokens + 1);

        // Assert
        Assert.Equal(secondsUntilTheNewestLeaves, wait);
        VerifyNothingRecorded();
    }

    [Fact]
    public async Task TryAcquireAsync_WaitsForTheOldestCall_WhenTheRequestBudgetIsSpentButTokensRemain()
    {
        // Arrange
        var maxRequests = Generated.NewRateLimitMaxRequests();
        var tokensPerCall = Generated.NewSmallTokenEstimate();
        var secondsUntilTheOldestLeaves = Generated.NewSecondsUntilTheWindowHasRoom();
        StubTrim();
        StubEntries(FullWindow(maxRequests, tokensPerCall, Seconds - (RedisOpenAIRateLimiter.WindowSeconds - secondsUntilTheOldestLeaves)));

        // Act
        var wait = await Limiter(maxRequests, RedisOpenAIRateLimiter.DeploymentTokensPerMinute)
            .TryAcquireAsync(tokensPerCall);

        // Assert
        Assert.Equal(secondsUntilTheOldestLeaves, wait);
        VerifyNothingRecorded();
    }

    [Fact]
    public void TheDefaultSpacing_SpreadsTheDeploymentsRequestsEvenlyAcrossTheMinute()
    {
        // Act
        var spreadAcrossTheMinute = RedisOpenAIRateLimiter.MinSecondsBetweenCalls * RedisOpenAIRateLimiter.DeploymentRequestsPerMinute;

        // Assert
        Assert.Equal(RedisOpenAIRateLimiter.WindowSeconds, spreadAcrossTheMinute);
    }

    [Fact]
    public async Task TryAcquireAsync_WaitsOutTheSpacing_AndRecordsNothing_WhenTheNewestCallIsTooRecentDespiteRoomInTheBudget()
    {
        // Arrange
        var secondsSinceTheNewestCall = Generated.NewExactlyRepresentableSecondsBelow(RedisOpenAIRateLimiter.MinSecondsBetweenCalls);
        var recordedTokens = Generated.NewSmallTokenEstimate();
        var estimatedTokens = Generated.NewSmallTokenEstimate();
        StubTrim();
        StubEntries(Entry(recordedTokens, Seconds - secondsSinceTheNewestCall));
        var limiter = new RedisOpenAIRateLimiter(
            _databaseMock.Object,
            timeProvider: _timeProvider);

        // Act
        var wait = await limiter.TryAcquireAsync(estimatedTokens);

        // Assert
        Assert.Equal(RedisOpenAIRateLimiter.MinSecondsBetweenCalls - secondsSinceTheNewestCall, wait);
        VerifyNothingRecorded();
    }

    [Fact]
    public async Task TryAcquireAsync_WaitsAWholeWindow_WhenTheEstimateAloneExceedsTheTokenBudget()
    {
        // Arrange
        var maxTokens = Random.Shared.Next(1_000, 100_000);
        StubTrim();
        StubEntries();

        // Act
        var wait = await Limiter(RedisOpenAIRateLimiter.DeploymentRequestsPerMinute, maxTokens)
            .TryAcquireAsync(maxTokens + 1);

        // Assert
        Assert.Equal(RedisOpenAIRateLimiter.WindowSeconds, wait);
        VerifyNothingRecorded();
    }

    private static SortedSetEntry Entry(int tokens, double score) =>
        new(RedisOpenAIRateLimiter.Member(Generated.NewOpenAICallId(), tokens), score);

    private static SortedSetEntry[] FullWindow(int count, int tokensPerCall, double oldestScore) =>
        [.. Enumerable.Range(0, count).Select(index => Entry(tokensPerCall, oldestScore + index))];

    private static void AssertTheGateWasReportedUnavailable(Exception? exception, Exception transportFault)
    {
        var unavailable = Assert.IsType<RateLimiterUnavailableException>(exception);
        Assert.Same(transportFault, unavailable.InnerException);
    }

    private RedisOpenAIRateLimiter Limiter(int maxRequests, int maxTokens) =>
        new(_databaseMock.Object, maxRequests, maxTokens, minSecondsBetweenCalls: RedisFixtureConstants.NoSpacingSeconds, _timeProvider);

    private RedisOpenAIRateLimiter DeploymentSizedLimiter() =>
        Limiter(RedisOpenAIRateLimiter.DeploymentRequestsPerMinute, RedisOpenAIRateLimiter.DeploymentTokensPerMinute);

    private void TheWindowTrimThrows(Exception transportFault) =>
        _databaseMock
            .Setup(d => d.SortedSetRemoveRangeByScoreAsync(RedisOpenAIRateLimiter.Key, RedisFixtureConstants.LowestScore, Seconds - RedisOpenAIRateLimiter.WindowSeconds, Exclude.None, CommandFlags.None))
            .ThrowsAsync(transportFault);

    private void StubTrim() =>
        _databaseMock
            .Setup(d => d.SortedSetRemoveRangeByScoreAsync(RedisOpenAIRateLimiter.Key, RedisFixtureConstants.LowestScore, Seconds - RedisOpenAIRateLimiter.WindowSeconds, Exclude.None, CommandFlags.None))
            .ReturnsAsync(RedisFixtureConstants.NothingRemoved);

    private void StubEntries(params SortedSetEntry[] entries) =>
        _databaseMock
            .Setup(d => d.SortedSetRangeByRankWithScoresAsync(RedisOpenAIRateLimiter.Key, RedisFixtureConstants.FirstRank, RedisFixtureConstants.LastRank, Order.Ascending, CommandFlags.None))
            .ReturnsAsync(entries);

    private void StubTransaction(Action<RedisValue, double> onAdd, bool admitted)
    {
        _databaseMock.Setup(d => d.CreateTransaction(It.IsAny<object?>())).Returns(_transactionMock.Object);
        _transactionMock
            .Setup(t => t.AddCondition(It.IsAny<Condition>()))
            .Returns((ConditionResult)RuntimeHelpers.GetUninitializedObject(typeof(ConditionResult)));
        _transactionMock
            .Setup(t => t.SortedSetAddAsync(
                RedisOpenAIRateLimiter.Key, It.IsAny<RedisValue>(), It.IsAny<double>(), SortedSetWhen.Always, CommandFlags.None))
            .Callback<RedisKey, RedisValue, double, SortedSetWhen, CommandFlags>(
                (_, member, score, _, _) => onAdd(member, score))
            .ReturnsAsync(true);
        _transactionMock
            .Setup(t => t.KeyExpireAsync(
                RedisOpenAIRateLimiter.Key, TimeSpan.FromSeconds(RedisOpenAIRateLimiter.WindowSeconds + RedisOpenAIRateLimiter.TtlMarginSeconds), ExpireWhen.Always, CommandFlags.None))
            .ReturnsAsync(true);
        _transactionMock.Setup(t => t.ExecuteAsync(CommandFlags.None)).ReturnsAsync(admitted);
    }

    private void VerifyNothingRecorded() =>
        _databaseMock.Verify(d => d.CreateTransaction(It.IsAny<object?>()), Times.Never);
}
