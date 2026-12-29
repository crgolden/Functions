namespace Functions.Churches.Moderation;

using System.Data;
using System.Data.Common;
using Azure.Messaging.ServiceBus;
using Functions.Extensions;
using Microsoft.Azure.Functions.Worker;

public class ContributionProcessor
{
    private const string InsertCorrectionSql = """
        INSERT INTO [dbo].[UserCorrections]
            ([Id], [ChurchId], [UserId], [Field], [OldValue], [NewValue], [Status], [CreatedAt])
        VALUES (@Id, @ChurchId, @UserId, @Field, @OldValue, @NewValue, 0, @CreatedAt)
        """;

    private readonly DbConnection _dbConnection;

    public ContributionProcessor(DbConnection dbConnection)
    {
        _dbConnection = dbConnection;
    }

    [Function(nameof(ContributionProcessor))]
    public async Task Run(
        [ServiceBusTrigger(ChurchQueueNames.Contributions, Connection = TriggerSettings.ServiceBusConnection, AutoCompleteMessages = false)]
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions messageActions,
        CancellationToken cancellationToken = default)
    {
        var payload = message.ReadJsonPayloadOrNull<ContributionPayload>();
        if (payload is null)
        {
            await ServiceBusSettlement.DeadLetterAsync(messageActions, message, DeadLetterReasons.MalformedPayload);
            return;
        }

        if (_dbConnection.State == ConnectionState.Closed)
        {
            await _dbConnection.OpenAsync(cancellationToken);
        }

        await using var cmd = _dbConnection.CreateCommand();
        cmd.CommandText = InsertCorrectionSql;
        cmd.AddParam(ChurchSqlParameters.Id, Guid.CreateVersion7(DateTimeOffset.UtcNow));
        cmd.AddParam(ChurchSqlParameters.ChurchId, payload.ChurchId);
        cmd.AddParam(ChurchSqlParameters.UserId, payload.UserId);
        cmd.AddParam(ChurchSqlParameters.Field, payload.Field);
        cmd.AddParam(ChurchSqlParameters.OldValue, (object?)payload.OldValue ?? DBNull.Value);
        cmd.AddParam(ChurchSqlParameters.NewValue, payload.NewValue);
        cmd.AddParam(ChurchSqlParameters.CreatedAt, DateTimeOffset.UtcNow);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
        await ServiceBusSettlement.CompleteAsync(messageActions, message);
    }
}
