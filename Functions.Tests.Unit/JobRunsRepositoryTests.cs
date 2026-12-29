namespace Functions.Tests.Unit;

using System.Data;
using System.Text.Json;
using Functions.Curator;
using Functions.Curator.Enrichment;
using Functions.Curator.Jobs;
using Functions.Curator.Library;
using Functions.Tests.Unit.TestSupport;

[Trait("Category", "Unit")]
public sealed class JobRunsRepositoryTests
{
    [Fact]
    public async Task ReapExpiredLeasesAsync_ReturnsEveryReapedRunId()
    {
        // Arrange
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithReader(ExpiredLeaseReaperTests.RunIdTable(first, second)));
        var repository = new JobRunsRepository(dataSource);

        // Act
        var reaped = await repository.ReapExpiredLeasesAsync(
            ExpiredLeaseReaper.AbandonedRunError,
            JobErrorCodes.Abandoned,
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal([first, second], reaped);
    }

    [Fact]
    public async Task ReapExpiredLeasesAsync_ReturnsNothing_WhenNoRunWasAbandoned()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithReader(ExpiredLeaseReaperTests.RunIdTable()));
        var repository = new JobRunsRepository(dataSource);

        // Act
        var reaped = await repository.ReapExpiredLeasesAsync(
            ExpiredLeaseReaper.AbandonedRunError,
            JobErrorCodes.Abandoned,
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(reaped);
    }

    [Fact]
    public async Task ReapExpiredLeasesAsync_TargetsOnlyRunningRowsWhoseLeaseIsLapsedOrAbsent()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithReader(ExpiredLeaseReaperTests.RunIdTable()));
        var repository = new JobRunsRepository(dataSource);

        // Act
        await repository.ReapExpiredLeasesAsync(
            ExpiredLeaseReaper.AbandonedRunError,
            JobErrorCodes.Abandoned,
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var sql = dataSource.ExecutedCommands[0].CapturedCommandText;
        Assert.Contains("WHERE status = 'running' AND (lease_expires_at IS NULL OR lease_expires_at <= now())", sql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TryBeginDeliveryAsync_ExcludesCancelledFromTheClaim_SoARedeliveryCannotResurrectOne()
    {
        // Arrange
        var cancelledRunId = Guid.NewGuid();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(null));
        var repository = new JobRunsRepository(dataSource);

        // Act
        await repository.TryBeginDeliveryAsync(
            cancelledRunId, Generated.NewJobRunSeq(), cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var sql = dataSource.ExecutedCommands[0].CapturedCommandText;

        Assert.Contains("status NOT IN ('succeeded', 'failed', 'cancelled')", sql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetAsync_ReturnsNull_WhenNoRunExists()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithReader(RunTable()));
        var repository = new JobRunsRepository(dataSource);

        // Act
        var run = await repository.GetAsync(Generated.NewRunId(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(run);
    }

    [Fact]
    public async Task GetAsync_ReadsResultSummary_WhenTheRunSucceededWithOne()
    {
        // Arrange
        var runId = Guid.NewGuid();
        var identitySub = Guid.NewGuid();
        var enrichedTitle = Generated.NewGameTitle();
        var storedSummary = JsonSerializer.Serialize(new LibraryRefreshResultSummary
        {
            RawgEnrichedTitles = [enrichedTitle],
            OpenCriticEnrichedTitles = [],
            RejectedProviders = [],
            UnavailableProviders = [],
        });
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithReader(RunTable(
            (runId, JobRunKinds.LibraryRefresh, identitySub, JobRunStatuses.Succeeded, null, Generated.NewJobSeq(), storedSummary))));
        var repository = new JobRunsRepository(dataSource);

        // Act
        var run = await repository.GetAsync(runId, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(run);
        Assert.Equal(storedSummary, run.ResultSummary);
        var roundTripped = JsonSerializer.Deserialize<LibraryRefreshResultSummary>(storedSummary);
        Assert.Equal([enrichedTitle], roundTripped?.RawgEnrichedTitles);
    }

    [Fact]
    public async Task GetAsync_ReturnsNullResultSummary_WhenTheRunHasNotSucceededYet()
    {
        // Arrange
        var runId = Guid.NewGuid();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithReader(RunTable(
            (runId, JobRunKinds.LibraryRefresh, null, JobRunStatuses.Running, null, Generated.NewJobSeq(), null))));
        var repository = new JobRunsRepository(dataSource);

        // Act
        var run = await repository.GetAsync(runId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(run?.ResultSummary);
    }

    [Fact]
    public async Task ReapExpiredLeasesAsync_SparesALapsedRunThatIsStillWithinTheRedeliveryWindow()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithReader(ExpiredLeaseReaperTests.RunIdTable()));
        var repository = new JobRunsRepository(dataSource);

        // Act
        await repository.ReapExpiredLeasesAsync(
            ExpiredLeaseReaper.AbandonedRunError,
            JobErrorCodes.Abandoned,
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var sql = dataSource.ExecutedCommands[0].CapturedCommandText;
        Assert.Contains("updated_at <= now() - make_interval(secs => @abandoned_after_seconds)", sql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReapExpiredLeasesAsync_WaitsAFullDayBeforeCallingARunAbandoned()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithReader(ExpiredLeaseReaperTests.RunIdTable()));
        var repository = new JobRunsRepository(dataSource);

        // Act
        await repository.ReapExpiredLeasesAsync(
            ExpiredLeaseReaper.AbandonedRunError,
            JobErrorCodes.Abandoned,
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal((double)TimeSpan.SecondsPerDay, dataSource.ExecutedCommands[0].Parameters[CuratorSqlParameters.AbandonedAfterSeconds].Value);
    }

    [Fact]
    public async Task ReapExpiredLeasesAsync_ClearsTheLease_SoAReapedRunIsNotReapedAgain()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithReader(ExpiredLeaseReaperTests.RunIdTable()));
        var repository = new JobRunsRepository(dataSource);

        // Act
        await repository.ReapExpiredLeasesAsync(
            ExpiredLeaseReaper.AbandonedRunError,
            JobErrorCodes.Abandoned,
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Contains("lease_expires_at = NULL", dataSource.ExecutedCommands[0].CapturedCommandText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TryMarkRateLimitedAsync_BumpsSeqAndReturnsItSoTheContinuationCanBeCheckpointed()
    {
        // Arrange
        var bumpedSeq = Generated.NewJobRunSeq();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithScalarResult(bumpedSeq));
        var repository = new JobRunsRepository(dataSource);

        // Act
        var seq = await repository.TryMarkRateLimitedAsync(
            Generated.NewRunId(),
            new { rate_limited_provider = EnrichmentProviderNames.OpenCritic },
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(bumpedSeq, seq);
        var sql = dataSource.ExecutedCommands[0].ExecutedSql;
        Assert.Contains("seq = seq + 1", sql, StringComparison.Ordinal);
        Assert.Contains("status = 'rate_limited'", sql, StringComparison.Ordinal);
        Assert.Contains("RETURNING seq", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(JobRunStatuses.Succeeded)]
    [InlineData(JobRunStatuses.Failed)]
    [InlineData(JobRunStatuses.RateLimited)]
    public async Task MarkingARunTerminal_RequiresItToStillBeRunning_SoACancelSurvivesTheInFlightWorker(
        string terminalStatus)
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        var repository = new JobRunsRepository(dataSource);
        var runId = Guid.NewGuid();

        // Act
        await MarkTerminalAsync(repository, terminalStatus, runId);

        // Assert
        var sql = dataSource.ExecutedCommands[0].ExecutedSql;
        Assert.Contains("AND status = 'running'", sql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TryMarkRateLimitedAsync_WhenTheRunIsNoLongerRunning_ReturnsNoSeqRatherThanThrowing()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        var repository = new JobRunsRepository(dataSource);

        // Act
        var seq = await repository.TryMarkRateLimitedAsync(
            Generated.NewRunId(),
            new { rate_limited_provider = EnrichmentProviderNames.OpenCritic },
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(seq);
    }

    [Fact]
    public async Task ReapExpiredLeasesAsync_MarksReapedRunsFailedRatherThanLeavingThemRunning()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithReader(ExpiredLeaseReaperTests.RunIdTable()));
        var repository = new JobRunsRepository(dataSource);

        // Act
        await repository.ReapExpiredLeasesAsync(
            ExpiredLeaseReaper.AbandonedRunError,
            JobErrorCodes.Abandoned,
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Contains("SET status = 'failed'", dataSource.ExecutedCommands[0].CapturedCommandText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReapExpiredLeasesAsync_WritesTheErrorCodeAlongsideTheProse_SoAReapIsNotJustAnUncodedFailure()
    {
        // Arrange
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(FakeDbCommand.WithReader(ExpiredLeaseReaperTests.RunIdTable()));
        var repository = new JobRunsRepository(dataSource);

        // Act
        await repository.ReapExpiredLeasesAsync(
            ExpiredLeaseReaper.AbandonedRunError,
            JobErrorCodes.Abandoned,
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var sql = dataSource.ExecutedCommands[0].CapturedCommandText;

        Assert.Contains("error = @error, error_code = @error_code", sql, StringComparison.Ordinal);
        Assert.Equal(JobErrorCodes.Abandoned, dataSource.ExecutedCommands[0].Parameters[CuratorSqlParameters.ErrorCode].Value);
    }

    private static async Task MarkTerminalAsync(JobRunsRepository repository, string terminalStatus, Guid runId)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        if (string.Equals(terminalStatus, JobRunStatuses.Succeeded, StringComparison.Ordinal))
        {
            await repository.TryMarkSucceededAsync(runId, null, cancellationToken);
        }
        else if (string.Equals(terminalStatus, JobRunStatuses.Failed, StringComparison.Ordinal))
        {
            await repository.TryMarkFailedAsync(
                runId,
                new JobFailure(JobErrorCodes.Unexpected, Generated.NewErrorMessage()),
                cancellationToken);
        }
        else
        {
            await repository.TryMarkRateLimitedAsync(runId, new { stage = Generated.NewFieldValue() }, cancellationToken);
        }
    }

    private static DataTable RunTable(params (Guid RunId, string Kind, Guid? IdentitySub, string Status, string? Error, int Seq, string? ResultSummary)[] rows)
    {
        var table = FakeResultSet.WithColumns(
            typeof(Guid),
            typeof(string),
            typeof(Guid),
            typeof(string),
            typeof(string),
            typeof(int),
            typeof(string));
        foreach (var row in rows)
        {
            table.Rows.Add(
                row.RunId,
                row.Kind,
                (object?)row.IdentitySub ?? DBNull.Value,
                row.Status,
                (object?)row.Error ?? DBNull.Value,
                row.Seq,
                (object?)row.ResultSummary ?? DBNull.Value);
        }

        return table;
    }
}
