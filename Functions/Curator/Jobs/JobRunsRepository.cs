namespace Functions.Curator.Jobs;

using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Functions.Extensions;

public sealed class JobRunsRepository
{
    public const double DefaultLeaseSeconds = 120.0;

    public const double DefaultAbandonedAfterSeconds = 24 * 60 * 60;

    private const string BeginDeliverySql = """
        UPDATE job_runs
        SET status = 'running', error = NULL, updated_at = now(),
            lease_expires_at = now() + make_interval(secs => @lease_seconds)
        WHERE run_id = @run_id AND seq = @expected_seq
          AND status NOT IN ('succeeded', 'failed', 'cancelled')
          AND (status <> 'running' OR lease_expires_at IS NULL OR lease_expires_at <= now())
        RETURNING run_id
        """;

    private const string RenewLeaseSql = """
        UPDATE job_runs SET lease_expires_at = now() + make_interval(secs => @lease_seconds)
        WHERE run_id = @run_id AND status = 'running'
        RETURNING run_id
        """;

    private const string ReleaseForRetrySql = """
        UPDATE job_runs SET lease_expires_at = NULL, updated_at = now()
        WHERE run_id = @run_id AND status = 'running'
        RETURNING run_id
        """;

    private const string MarkSucceededSql = """
        UPDATE job_runs SET status = 'succeeded', result_summary = @result_summary::jsonb, updated_at = now(),
            lease_expires_at = NULL
        WHERE run_id = @run_id AND status = 'running'
        RETURNING run_id
        """;

    private const string MarkRateLimitedSql = """
        UPDATE job_runs SET status = 'rate_limited', result_summary = @result_summary::jsonb, seq = seq + 1,
            updated_at = now(), lease_expires_at = NULL
        WHERE run_id = @run_id AND status = 'running'
        RETURNING seq
        """;

    private const string MarkFailedSql = """
        UPDATE job_runs SET status = 'failed', error = @error, error_code = @error_code,
            updated_at = now(), lease_expires_at = NULL
        WHERE run_id = @run_id AND status = 'running'
        RETURNING run_id
        """;

    private const string ReapExpiredLeasesSql = """
        UPDATE job_runs
        SET status = 'failed', error = @error, error_code = @error_code, updated_at = now(),
            lease_expires_at = NULL
        WHERE status = 'running' AND (lease_expires_at IS NULL OR lease_expires_at <= now())
          AND updated_at <= now() - make_interval(secs => @abandoned_after_seconds)
        RETURNING run_id
        """;

    private const string GetRunSql = """
        SELECT run_id, kind, identity_sub, status, error, seq, result_summary FROM job_runs WHERE run_id = @run_id
        """;

    private readonly DbDataSource _dataSource;

    public JobRunsRepository(DbDataSource dataSource) => _dataSource = dataSource;

    public async Task<bool> TryBeginDeliveryAsync(
        Guid runId,
        int expectedSeq,
        double leaseSeconds = DefaultLeaseSeconds,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = BeginDeliverySql;
        cmd.AddParam(CuratorSqlParameters.LeaseSeconds, leaseSeconds);
        cmd.AddParam(CuratorSqlParameters.RunId, runId);
        cmd.AddParam(CuratorSqlParameters.ExpectedSeq, expectedSeq);
        return await cmd.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task<bool> RenewLeaseAsync(
        Guid runId,
        double leaseSeconds = DefaultLeaseSeconds,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = RenewLeaseSql;
        cmd.AddParam(CuratorSqlParameters.LeaseSeconds, leaseSeconds);
        cmd.AddParam(CuratorSqlParameters.RunId, runId);
        return await cmd.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task<bool> TryReleaseForRetryAsync(
        Guid runId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = ReleaseForRetrySql;
        cmd.AddParam(CuratorSqlParameters.RunId, runId);
        return await cmd.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task<bool> TryMarkSucceededAsync(
        Guid runId,
        object? resultSummary,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = MarkSucceededSql;
        var json = resultSummary is null ? null : JsonSerializer.Serialize(resultSummary);
        cmd.AddParam(CuratorSqlParameters.ResultSummary, (object?)json ?? DBNull.Value);
        cmd.AddParam(CuratorSqlParameters.RunId, runId);
        return await cmd.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task<int?> TryMarkRateLimitedAsync(
        Guid runId,
        object resultSummary,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = MarkRateLimitedSql;
        cmd.AddParam(CuratorSqlParameters.ResultSummary, JsonSerializer.Serialize(resultSummary));
        cmd.AddParam(CuratorSqlParameters.RunId, runId);
        var seq = await cmd.ExecuteScalarAsync(cancellationToken);
        return seq is null ? null : Convert.ToInt32(seq, CultureInfo.InvariantCulture);
    }

    public async Task<bool> TryMarkFailedAsync(
        Guid runId,
        JobFailure failure,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = MarkFailedSql;
        cmd.AddParam(CuratorSqlParameters.Error, failure.Message);
        cmd.AddParam(CuratorSqlParameters.ErrorCode, failure.ErrorCode);
        cmd.AddParam(CuratorSqlParameters.RunId, runId);
        return await cmd.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task<IReadOnlyList<Guid>> ReapExpiredLeasesAsync(
        string error,
        string errorCode,
        double abandonedAfterSeconds = DefaultAbandonedAfterSeconds,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = ReapExpiredLeasesSql;
        cmd.AddParam(CuratorSqlParameters.Error, error);
        cmd.AddParam(CuratorSqlParameters.ErrorCode, errorCode);
        cmd.AddParam(CuratorSqlParameters.AbandonedAfterSeconds, abandonedAfterSeconds);

        var reaped = new List<Guid>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            reaped.Add(reader.GetGuid(0));
        }

        return reaped;
    }

    public async Task<JobRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = GetRunSql;
        cmd.AddParam(CuratorSqlParameters.RunId, runId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new JobRun(
            reader.GetGuid(JobRunColumns.RunId),
            reader.GetString(JobRunColumns.Kind),
            reader.IsDBNull(JobRunColumns.IdentitySub) ? null : reader.GetGuid(JobRunColumns.IdentitySub),
            reader.GetString(JobRunColumns.Status),
            reader.IsDBNull(JobRunColumns.Error) ? null : reader.GetString(JobRunColumns.Error),
            reader.GetInt32(JobRunColumns.Seq))
        {
            ResultSummary = reader.IsDBNull(JobRunColumns.ResultSummary) ? null : reader.GetString(JobRunColumns.ResultSummary),
        };
    }

    private static class JobRunColumns
    {
        public const int RunId = 0;
        public const int Kind = 1;
        public const int IdentitySub = 2;
        public const int Status = 3;
        public const int Error = 4;
        public const int Seq = 5;
        public const int ResultSummary = 6;
    }
}
