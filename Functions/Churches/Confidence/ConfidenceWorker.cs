namespace Functions.Churches.Confidence;

using System.Data;
using System.Data.Common;
using Azure.Messaging.ServiceBus;
using Functions.Extensions;
using Microsoft.Azure.Functions.Worker;

public sealed class ConfidenceWorker
{
    internal const string FunctionName = "CalculateConfidenceScore";
    private const string UpdateScoreSql = "UPDATE [dbo].[Churches] SET [ConfidenceScore] = @Score, [UpdatedAt] = @Now WHERE [Id] = @Id";

    private const string ScoringInputsSql = """
        SELECT [CanonicalName], [City], [State], [Zip], [Latitude], [Longitude],
               [PhoneNumber], [Website], [EmailAddress], [DenominationId], [WorshipStyle], [LastVerifiedAt],
               (SELECT COUNT(1) FROM [dbo].[ChurchAttributes] WHERE [ChurchId] = @Id) AS [AttributeCount]
        FROM [dbo].[Churches] WHERE [Id] = @Id
        """;

    private const int CanonicalNameColumn = 0;
    private const int CityColumn = 1;
    private const int StateColumn = 2;
    private const int ZipColumn = 3;
    private const int LatitudeColumn = 4;
    private const int LongitudeColumn = 5;
    private const int PhoneNumberColumn = 6;
    private const int WebsiteColumn = 7;
    private const int EmailAddressColumn = 8;
    private const int DenominationIdColumn = 9;
    private const int WorshipStyleColumn = 10;
    private const int LastVerifiedAtColumn = 11;
    private const int AttributeCountColumn = 12;

    private readonly DbConnection _dbConnection;

    public ConfidenceWorker(DbConnection dbConnection) => _dbConnection = dbConnection;

    [Function(FunctionName)]
    public async Task Run(
        [ServiceBusTrigger(ChurchQueueNames.ConfidenceRequests, Connection = TriggerSettings.ServiceBusConnection, AutoCompleteMessages = false)]
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions messageActions,
        CancellationToken cancellationToken = default)
    {
        var payload = message.ReadJsonPayloadOrNull<ConfidenceRequest>();
        if (payload is null || payload.ChurchId == Guid.Empty)
        {
            await ServiceBusSettlement.DeadLetterAsync(messageActions, message, DeadLetterReasons.MalformedPayload);
            return;
        }

        await RecalculateAsync(payload.ChurchId, cancellationToken);
        await ServiceBusSettlement.CompleteAsync(messageActions, message);
    }

    internal async Task RecalculateAsync(Guid churchId, CancellationToken ct)
    {
        if (_dbConnection.State == ConnectionState.Closed)
        {
            await _dbConnection.OpenAsync(ct);
        }

        if (await LoadScoringInputsAsync(churchId, ct) is not { } scoring)
        {
            return;
        }

        var score = ConfidenceScoreCalculator.Calculate(scoring.Inputs, scoring.AttributeCount);

        await using var updateCmd = _dbConnection.CreateCommand();
        updateCmd.CommandText = UpdateScoreSql;
        updateCmd.AddParam(ChurchSqlParameters.Score, score);
        updateCmd.AddParam(ChurchSqlParameters.Now, DateTimeOffset.UtcNow);
        updateCmd.AddParam(ChurchSqlParameters.Id, churchId);
        await updateCmd.ExecuteNonQueryAsync(ct);
    }

    private async Task<(ConfidenceInputs Inputs, int AttributeCount)?> LoadScoringInputsAsync(Guid churchId, CancellationToken ct)
    {
        await using var cmd = _dbConnection.CreateCommand();
        cmd.CommandText = ScoringInputsSql;
        cmd.AddParam(ChurchSqlParameters.Id, churchId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        var inputs = new ConfidenceInputs(
            reader[CanonicalNameColumn] as string,
            reader[CityColumn] as string,
            reader[StateColumn] as string,
            reader[ZipColumn] as string,
            reader[LatitudeColumn] is double lat ? lat : 0,
            reader[LongitudeColumn] is double lng ? lng : 0,
            reader[PhoneNumberColumn] as string,
            reader[WebsiteColumn] as string,
            reader[EmailAddressColumn] as string,
            reader[DenominationIdColumn] is Guid,
            reader[WorshipStyleColumn] is int ws ? ws : 0,
            reader.IsDBNull(LastVerifiedAtColumn) ? null : reader.GetFieldValue<DateTimeOffset>(LastVerifiedAtColumn));
        return (inputs, reader[AttributeCountColumn] is int attributeCount ? attributeCount : 0);
    }
}
