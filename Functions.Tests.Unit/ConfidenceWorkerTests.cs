namespace Functions.Tests.Unit;

using System.Data;
using Azure.Messaging.ServiceBus;
using Functions.Churches;
using Functions.Churches.Confidence;
using Functions.Tests.Unit.TestSupport;
using Microsoft.Azure.Functions.Worker;
using Moq;

[Trait("Category", "Unit")]
public sealed class ConfidenceWorkerTests
{
    [Fact]
    public async Task Run_WhenTheLockIsLostDeadLetteringANullPayload_DoesNotRethrow()
    {
        // Arrange
        var connection = new FakeDbConnection();
        var worker = new ConfidenceWorker(connection);
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromObjectAsJson<ConfidenceRequest?>(null));
        var actions = new Mock<ServiceBusMessageActions>(MockBehavior.Strict);
        actions
            .Setup(a => a.DeadLetterMessageAsync(message, null, DeadLetterReasons.MalformedPayload, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(HostSettlementFaults.LockLost());

        // Act
        var exception = await Record.ExceptionAsync(() => worker.Run(message, actions.Object, TestContext.Current.CancellationToken));

        // Assert
        Assert.Null(exception);
        Assert.Empty(connection.ExecutedCommands);
    }

    [Fact]
    public async Task RecalculateAsync_ChurchFound_ReadsTheChurchAndItsAttributeCountInOneQueryThenUpdatesTheScore()
    {
        // Arrange
        var churchId = Guid.CreateVersion7(DateTimeOffset.UtcNow);
        var attributeCount = Generated.NewCount();
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(PopulatedChurchTable(attributeCount)));
        var worker = new ConfidenceWorker(connection);

        // Act
        await worker.RecalculateAsync(churchId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Collection(
            connection.ExecutedCommands,
            load => Assert.Contains("FROM [dbo].[ChurchAttributes]", load.CommandText, StringComparison.Ordinal),
            update => Assert.Contains("UPDATE [dbo].[Churches]", update.CommandText, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RecalculateAsync_ChurchNotFound_DoesNotUpdate()
    {
        // Arrange
        var churchId = Guid.CreateVersion7(DateTimeOffset.UtcNow);
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(EmptyChurchTable()));
        var worker = new ConfidenceWorker(connection);

        // Act
        await worker.RecalculateAsync(churchId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Single(connection.ExecutedCommands);
    }

    [Fact]
    public async Task RecalculateAsync_ScoresTheAttributeCountReadAlongsideTheChurch()
    {
        // Arrange
        var churchId = Guid.CreateVersion7(DateTimeOffset.UtcNow);
        var canonicalName = Generated.NewChurchName();
        var attributeCount = Generated.NewCount();
        var expectedScore = ConfidenceScoreCalculator.Calculate(
            new ConfidenceInputs(canonicalName, null, null, null, default, default, null, null, null, false, default, null),
            attributeCount);
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(SparseChurchTable(canonicalName, DBNull.Value, attributeCount)));
        var worker = new ConfidenceWorker(connection);

        // Act
        await worker.RecalculateAsync(churchId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expectedScore, Assert.IsType<decimal>(ScoreUpdate(connection).Parameters[ChurchSqlParameters.Score].Value));
    }

    [Fact]
    public async Task RecalculateAsync_LastVerifiedAtStored_ScoresTheStoredInstantRatherThanNull()
    {
        // Arrange
        var churchId = Guid.CreateVersion7(DateTimeOffset.UtcNow);
        var canonicalName = Generated.NewChurchName();
        var lastVerifiedAt = Generated.NewUtcTimestamp();
        const int noAttributes = 0;
        var expectedScore = ConfidenceScoreCalculator.Calculate(
            new ConfidenceInputs(canonicalName, null, null, null, default, default, null, null, null, false, default, lastVerifiedAt),
            noAttributes);
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(SparseChurchTable(canonicalName, lastVerifiedAt, noAttributes)));
        var worker = new ConfidenceWorker(connection);

        // Act
        await worker.RecalculateAsync(churchId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expectedScore, Assert.IsType<decimal>(ScoreUpdate(connection).Parameters[ChurchSqlParameters.Score].Value));
    }

    [Fact]
    public async Task RecalculateAsync_LastVerifiedAtAbsent_ScoresWithoutTheFreshnessWeight()
    {
        // Arrange
        var churchId = Guid.CreateVersion7(DateTimeOffset.UtcNow);
        var canonicalName = Generated.NewChurchName();
        const int noAttributes = 0;
        var expectedScore = ConfidenceScoreCalculator.Calculate(
            new ConfidenceInputs(canonicalName, null, null, null, default, default, null, null, null, false, default, null),
            noAttributes);
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(SparseChurchTable(canonicalName, DBNull.Value, noAttributes)));
        var worker = new ConfidenceWorker(connection);

        // Act
        await worker.RecalculateAsync(churchId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expectedScore, Assert.IsType<decimal>(ScoreUpdate(connection).Parameters[ChurchSqlParameters.Score].Value));
    }

    [Fact]
    public async Task RecalculateAsync_ChurchFound_BindsUpdatedAtAsDateTimeOffset()
    {
        // Arrange
        var churchId = Guid.CreateVersion7(DateTimeOffset.UtcNow);
        var attributeCount = Generated.NewCount();
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(PopulatedChurchTable(attributeCount)));
        var worker = new ConfidenceWorker(connection);

        // Act
        await worker.RecalculateAsync(churchId, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<DateTimeOffset>(ScoreUpdate(connection).Parameters[ChurchSqlParameters.Now].Value);
    }

    private static FakeDbCommand ScoreUpdate(FakeDbConnection connection) =>
        connection.ExecutedCommands.Single(command => command.CommandText.Contains("UPDATE [dbo].[Churches]", StringComparison.Ordinal));

    private static DataTable EmptyChurchTable()
    {
        var table = FakeResultSet.WithColumns(
            typeof(string),
            typeof(string),
            typeof(string),
            typeof(string),
            typeof(double),
            typeof(double),
            typeof(string),
            typeof(string),
            typeof(string),
            typeof(Guid),
            typeof(int),
            typeof(DateTimeOffset),
            typeof(int));
        return table;
    }

    private static DataTable SparseChurchTable(string canonicalName, object lastVerifiedAt, int attributeCount)
    {
        var table = EmptyChurchTable();
        table.Rows.Add(
            canonicalName,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            lastVerifiedAt,
            attributeCount);
        return table;
    }

    private static DataTable PopulatedChurchTable(int attributeCount)
    {
        var table = EmptyChurchTable();
        table.Rows.Add(
            Generated.NewChurchName(),
            Generated.NewCity(),
            Generated.NewStateCodeText(),
            Generated.NewZip(),
            Generated.NewScoredLatitude(),
            Generated.NewScoredLongitude(),
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            Generated.NewWorshipStyleCodeOtherThanUnknown(),
            DBNull.Value,
            attributeCount);
        return table;
    }
}
