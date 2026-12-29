// Copyright © Erickson Lopez. MIT License.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace EricksonLopez.Processes.Storage.PostgreSql;

/// <summary>
/// Coordinates distributed background recovery of stale or timed-out process instances in PostgreSQL using transaction-scoped advisory locks (<c>pg_try_advisory_xact_lock</c>).
/// </summary>
/// <remarks>
/// Supports crash recovery and step idempotency invariants by serializing stale-instance scans across worker replicas without holding long-lived external locks.
/// </remarks>
/// <typeparam name="TState">The process domain state type.</typeparam>
public sealed partial class PostgreSqlProcessSweeper<TState>
    where TState : notnull
{
    private static readonly ActivitySource SweeperActivitySource = new("EricksonLopez.Processes", "3.0.0");

    private readonly string _connectionString;
    private readonly IProcessStateSerializer<TState> _serializer;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PostgreSqlProcessSweeper<TState>>? _logger;
    private readonly string _tableName;
    private readonly string _quotedTableName;
    private readonly TimeSpan _staleThreshold;
    private readonly TimeSpan _sweepInterval;
    private readonly int _batchSize;
    private readonly long _advisoryLockKey;
    private readonly int[] _targetStatusValues;
    private readonly string _selectStaleSql;

    /// <summary>
    /// Gets the properly double-quoted PostgreSQL table identifier scanned by this sweeper.
    /// </summary>
    public string QuotedTableName => _quotedTableName;

    /// <summary>
    /// Gets the 64-bit PostgreSQL advisory lock key used with <c>pg_try_advisory_xact_lock</c>.
    /// </summary>
    public long AdvisoryLockKey => _advisoryLockKey;

    /// <summary>
    /// Initializes a new instance of the <see cref="PostgreSqlProcessSweeper{TState}"/> class.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="serializer">The state serializer used to hydrate swept process instances.</param>
    /// <param name="options">Optional sweeper configuration options, or <see langword="null"/> for defaults.</param>
    /// <param name="timeProvider">Optional time provider for deterministic stale cutoff and interval evaluation, or <see langword="null"/> to use <see cref="TimeProvider.System"/>.</param>
    /// <param name="logger">Optional structured logger instance.</param>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is <see langword="null"/> or white-space.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="serializer"/> is <see langword="null"/>.</exception>
    public PostgreSqlProcessSweeper(
        string connectionString,
        IProcessStateSerializer<TState> serializer,
        PostgreSqlProcessSweeperOptions? options = null,
        TimeProvider? timeProvider = null,
        ILogger<PostgreSqlProcessSweeper<TState>>? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(serializer);

        var opt = options ?? new PostgreSqlProcessSweeperOptions();
        _connectionString = connectionString;
        _serializer = serializer;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
        _tableName = opt.TableName;
        _quotedTableName = PostgreSqlProcessSchema.ValidateAndQuoteTableName(opt.TableName);
        _staleThreshold = opt.StaleThreshold;
        _sweepInterval = opt.SweepInterval;
        _batchSize = opt.BatchSize;
        _advisoryLockKey = opt.AdvisoryLockKey ?? ComputeAdvisoryLockKey(opt.TableName);

        var statusValues = new int[opt.TargetStatuses.Count];
        for (var i = 0; i < opt.TargetStatuses.Count; i++)
        {
            statusValues[i] = (int)opt.TargetStatuses[i];
        }

        _targetStatusValues = statusValues;
        _selectStaleSql = $"""
            SELECT process_id, process_type, version, status, revision, correlation_id,
                   state_payload, recorded_compensations, created_at, updated_at, completed_at
            FROM {_quotedTableName}
            WHERE status = ANY($1)
              AND updated_at <= $2
            ORDER BY updated_at ASC, process_id ASC
            LIMIT $3;
            """;
    }

    /// <summary>
    /// Computes a deterministic 64-bit PostgreSQL advisory lock key for the given table name using SHA-256.
    /// </summary>
    /// <param name="tableName">The validated PostgreSQL table name.</param>
    /// <returns>A deterministic 64-bit signed integer suitable for <c>pg_try_advisory_xact_lock</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tableName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tableName"/> is not a valid SQL identifier.</exception>
    public static long ComputeAdvisoryLockKey(string tableName)
    {
        _ = PostgreSqlProcessSchema.ValidateAndQuoteTableName(tableName);
        var input = $"EricksonLopez.Processes.Sweeper:{tableName}";
        Span<byte> hash = stackalloc byte[32];
        Span<byte> utf8 = stackalloc byte[Encoding.UTF8.GetMaxByteCount(input.Length)];
        var written = Encoding.UTF8.GetBytes(input, utf8);
        SHA256.HashData(utf8[..written], hash);
        return BinaryPrimitives.ReadInt64BigEndian(hash);
    }

    /// <summary>
    /// Executes a single sweep cycle guarded by <c>pg_try_advisory_xact_lock</c>, invoking <paramref name="onStuckProcess"/> for each stale non-terminal process instance found.
    /// </summary>
    /// <param name="onStuckProcess">The asynchronous recovery callback invoked for each stale process instance while the advisory lock transaction is held.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the sweep operation.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) sweep cycle.
    /// The result contains a <see cref="PostgreSqlProcessSweepResult"/> describing whether the lock was acquired and how many instances were inspected and recovered.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="onStuckProcess"/> is <see langword="null"/>.</exception>
    public async ValueTask<PostgreSqlProcessSweepResult> SweepOnceAsync(
        Func<ProcessInstance<TState>, CancellationToken, ValueTask> onStuckProcess,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onStuckProcess);

        var now = _timeProvider.GetUtcNow();
        var staleBefore = now - _staleThreshold;

        using var activity = SweeperActivitySource.HasListeners()
            ? SweeperActivitySource.StartActivity("db.sweep", ActivityKind.Client)
            : null;
        if (activity is not null)
        {
            activity.SetTag("db.system", "postgresql");
            activity.SetTag("db.collection.name", _tableName);
            activity.SetTag("process.sweeper.lock_key", _advisoryLockKey);
        }

        var connection = new NpgsqlConnection(_connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                var acquired = await TryAcquireTransactionAdvisoryLockAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
                if (!acquired)
                {
                    await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    activity?.SetTag("process.sweeper.lock_acquired", false);
                    return new PostgreSqlProcessSweepResult(LockAcquired: false, InspectedCount: 0, RecoveredCount: 0, SweptAt: now);
                }

                activity?.SetTag("process.sweeper.lock_acquired", true);
                var staleInstances = await QueryStaleInstancesAsync(connection, transaction, staleBefore, cancellationToken).ConfigureAwait(false);

                var recoveredCount = 0;
                foreach (var instance in staleInstances)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await onStuckProcess(instance, cancellationToken).ConfigureAwait(false);
                    recoveredCount++;
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                activity?.SetTag("process.sweeper.inspected_count", staleInstances.Count);
                activity?.SetTag("process.sweeper.recovered_count", recoveredCount);

                if (_logger is not null && staleInstances.Count > 0)
                {
                    LogSweepCompleted(_logger, _tableName, staleInstances.Count, recoveredCount);
                }

                return new PostgreSqlProcessSweepResult(
                    LockAcquired: true,
                    InspectedCount: staleInstances.Count,
                    RecoveredCount: recoveredCount,
                    SweptAt: now);
            }
        }
    }

    /// <summary>
    /// Runs periodic sweep cycles on the configured <see cref="PostgreSqlProcessSweeperOptions.SweepInterval"/> until <paramref name="cancellationToken"/> is canceled.
    /// </summary>
    /// <param name="onStuckProcess">The asynchronous recovery callback invoked for each stale process instance.</param>
    /// <param name="cancellationToken">A token that stops the periodic sweep loop when canceled.</param>
    /// <param name="onSweepError">Optional callback invoked if a non-fatal exception occurs during a sweep cycle so the loop remains resilient.</param>
    /// <returns>A task representing the background sweep loop.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="onStuckProcess"/> is <see langword="null"/>.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Background sweep loop reports transient errors via callback/logger and continues running until canceled.")]
    public async Task RunAsync(
        Func<ProcessInstance<TState>, CancellationToken, ValueTask> onStuckProcess,
        CancellationToken cancellationToken,
        Action<Exception>? onSweepError = null)
    {
        ArgumentNullException.ThrowIfNull(onStuckProcess);

        using var timer = new PeriodicTimer(_sweepInterval, _timeProvider);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await SweepOnceAsync(onStuckProcess, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    if (_logger is not null)
                    {
                        LogSweepFailed(_logger, _tableName, ex);
                    }

                    onSweepError?.Invoke(ex);
                }

                await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected on host shutdown cancellation.
        }
    }

    private async ValueTask<bool> TryAcquireTransactionAdvisoryLockAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string lockSql = "SELECT pg_try_advisory_xact_lock($1);";
        var cmd = CreateCommand(lockSql, connection, transaction);
        await using (cmd.ConfigureAwait(false))
        {
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = _advisoryLockKey });
            var result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return result is true;
        }
    }

    private async ValueTask<List<ProcessInstance<TState>>> QueryStaleInstancesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DateTimeOffset staleBefore,
        CancellationToken cancellationToken)
    {
        var results = new List<ProcessInstance<TState>>();
        var cmd = CreateCommand(_selectStaleSql, connection, transaction);
        await using (cmd.ConfigureAwait(false))
        {
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Integer, Value = _targetStatusValues });
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = staleBefore.ToUniversalTime() });
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = _batchSize });

            var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    results.Add(MapFromReader(reader));
                }
            }
        }

        return results;
    }

    private ProcessInstance<TState> MapFromReader(NpgsqlDataReader reader)
    {
        var id = new ProcessId(reader.GetGuid(0));
        var type = ProcessType.From(reader.GetString(1));
        var version = new ProcessVersion(reader.GetInt32(2));
        var status = (ProcessStatus)reader.GetInt32(3);
        var revision = Revision.From(reader.GetInt64(4));
        var correlationId = CorrelationId.From(reader.GetString(5));
        var jsonPayload = reader.GetString(6);
        var compensationsJson = reader.IsDBNull(7) ? "[]" : reader.GetString(7);
        var createdAt = reader.GetFieldValue<DateTimeOffset>(8);
        var updatedAt = reader.GetFieldValue<DateTimeOffset>(9);
        var completedAt = reader.IsDBNull(10) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(10);

        var payloadBytes = Encoding.UTF8.GetBytes(jsonPayload);
        var state = _serializer.Deserialize(payloadBytes);
        var compensations = CompensationStepJsonSerializer.Deserialize(compensationsJson);

        return new ProcessInstance<TState>(
            id: id,
            type: type,
            version: version,
            status: status,
            revision: revision,
            correlationId: correlationId,
            createdAt: createdAt,
            updatedAt: updatedAt,
            completedAt: completedAt,
            state: state,
            recordedCompensations: compensations);
    }

    private static NpgsqlCommand CreateCommand(string sql, NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = transaction;
        return cmd;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "PostgreSQL process sweeper processed {InspectedCount} stale instance(s) and recovered {RecoveredCount} in table '{TableName}'.")]
    private static partial void LogSweepCompleted(ILogger logger, string tableName, int inspectedCount, int recoveredCount);

    [LoggerMessage(Level = LogLevel.Error, Message = "PostgreSQL process sweeper cycle failed for table '{TableName}'.")]
    private static partial void LogSweepFailed(ILogger logger, string tableName, Exception exception);
}
