namespace Functions.Tests.Unit;

using Functions.Curator.Psn;
using Functions.Tests.Unit.TestSupport;
using Microsoft.Extensions.Time.Testing;
using Moq;
using StackExchange.Redis;

[Trait("Category", "Unit")]
public sealed class RedisPsnRateLimiterTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
    private static readonly double NowUnixSeconds = Now.ToUnixTimeMilliseconds() / (double)TimeSpan.MillisecondsPerSecond;

    private static readonly int MaxRequests = Generated.NewRateLimitMaxRequests();

    private static readonly double WindowSeconds = Generated.NewRateLimitWindowSeconds();

    private readonly Mock<IDatabase> _databaseMock = new(MockBehavior.Strict);
    private readonly FakeTimeProvider _timeProvider = new(Now);

    [Fact]
    public void DefaultKey_IsSharedByEveryAccount_SoTheBudgetMatchesPlayStationsPerClientQuota()
    {
        // Act
        var defaultKey = RedisPsnRateLimiter.DefaultKey;

        // Assert
        Assert.Equal("curator:psn:ratelimit", defaultKey);
    }

    [Fact]
    public async Task AcquireAsync_TrimsTheWindowRecordsTheCallAndRefreshesTheTtl()
    {
        // Arrange
        var seconds = NowUnixSeconds;
        StubTrim(seconds - WindowSeconds);
        StubLength(ElementCountConstants.None);
        var score = double.NaN;
        StubAdd(s => score = s);
        StubExpire();

        // Act
        await Limiter().AcquireAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(seconds, score);
        _databaseMock.Verify(
            d => d.KeyExpireAsync(RedisPsnRateLimiter.DefaultKey, TimeSpan.FromSeconds(WindowSeconds + RedisPsnRateLimiter.TtlMarginSeconds), ExpireWhen.Always, CommandFlags.None),
            Times.Once);
    }

    [Fact]
    public async Task AcquireAsync_DoesNotInspectTheOldestCall_WhenTheWindowHasRoom()
    {
        // Arrange
        StubTrim(NowUnixSeconds - WindowSeconds);
        StubLength(MaxRequests - 1);
        StubAdd();
        StubExpire();

        // Act
        await Limiter().AcquireAsync(TestContext.Current.CancellationToken);

        // Assert
        _databaseMock.Verify(
            d => d.SortedSetRangeByRankWithScoresAsync(
                It.IsAny<RedisKey>(), It.IsAny<long>(), It.IsAny<long>(), It.IsAny<Order>(), It.IsAny<CommandFlags>()),
            Times.Never);
    }

    [Fact]
    public async Task AcquireAsync_WaitsUntilTheOldestCallLeavesTheWindow_WhenTheBudgetIsSpent()
    {
        // Arrange
        var secondsUntilTheWindowHasRoom = Generated.NewSecondsUntilTheWindowHasRoom();
        var seconds = NowUnixSeconds;
        StubTrim(seconds - WindowSeconds);
        StubLength(MaxRequests);
        StubOldest(seconds - (WindowSeconds - secondsUntilTheWindowHasRoom));
        StubAdd();
        StubExpire();

        // Act
        var acquire = Limiter().AcquireAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.False(acquire.IsCompleted);
        _timeProvider.Advance(TimeSpan.FromSeconds(secondsUntilTheWindowHasRoom));
        await acquire;
    }

    [Fact]
    public async Task AcquireAsync_DoesNotWait_WhenTheOldestCallHasAlreadyLeftTheWindow()
    {
        // Arrange
        var seconds = NowUnixSeconds;
        StubTrim(seconds - WindowSeconds);
        StubLength(MaxRequests);
        StubOldest(seconds - WindowSeconds);
        StubAdd();
        StubExpire();

        // Act
        var acquire = Limiter().AcquireAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.True(acquire.IsCompleted);
        await acquire;
    }

    [Fact]
    public async Task AcquireAsync_DoesNotWait_WhenTheWindowIsFullButHoldsNoEntries()
    {
        // Arrange
        StubTrim(NowUnixSeconds - WindowSeconds);
        StubLength(MaxRequests);
        _databaseMock
            .Setup(d => d.SortedSetRangeByRankWithScoresAsync(RedisPsnRateLimiter.DefaultKey, RedisFixtureConstants.FirstRank, RedisFixtureConstants.FirstRank, Order.Ascending, CommandFlags.None))
            .ReturnsAsync([]);
        StubAdd();
        StubExpire();

        // Act
        var acquire = Limiter().AcquireAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.True(acquire.IsCompleted);
        await acquire;
    }

    private RedisPsnRateLimiter Limiter() =>
        new(_databaseMock.Object, RedisPsnRateLimiter.DefaultKey, MaxRequests, WindowSeconds, _timeProvider);

    private void StubTrim(double windowStart) =>
        _databaseMock
            .Setup(d => d.SortedSetRemoveRangeByScoreAsync(RedisPsnRateLimiter.DefaultKey, RedisFixtureConstants.LowestScore, windowStart, Exclude.None, CommandFlags.None))
            .ReturnsAsync(RedisFixtureConstants.NothingRemoved);

    private void StubLength(long count) =>
        _databaseMock
            .Setup(d => d.SortedSetLengthAsync(
                RedisPsnRateLimiter.DefaultKey, double.NegativeInfinity, double.PositiveInfinity, Exclude.None, CommandFlags.None))
            .ReturnsAsync(count);

    private void StubOldest(double score) =>
        _databaseMock
            .Setup(d => d.SortedSetRangeByRankWithScoresAsync(RedisPsnRateLimiter.DefaultKey, RedisFixtureConstants.FirstRank, RedisFixtureConstants.FirstRank, Order.Ascending, CommandFlags.None))
            .ReturnsAsync([new SortedSetEntry(Generated.NewToken(), score)]);

    private void StubAdd(Action<double>? onScore = null) =>
        _databaseMock
            .Setup(d => d.SortedSetAddAsync(
                RedisPsnRateLimiter.DefaultKey, It.IsAny<RedisValue>(), It.IsAny<double>(), SortedSetWhen.Always, CommandFlags.None))
            .Callback<RedisKey, RedisValue, double, SortedSetWhen, CommandFlags>(
                (_, _, score, _, _) => onScore?.Invoke(score))
            .ReturnsAsync(true);

    private void StubExpire() =>
        _databaseMock
            .Setup(d => d.KeyExpireAsync(
                RedisPsnRateLimiter.DefaultKey, TimeSpan.FromSeconds(WindowSeconds + RedisPsnRateLimiter.TtlMarginSeconds), ExpireWhen.Always, CommandFlags.None))
            .ReturnsAsync(true);
}
