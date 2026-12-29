// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace EricksonLopez.Processes.Storage.PostgreSql;

/// <summary>
/// Provides a PostgreSQL implementation of <see cref="IProcessStore{TState}"/> using raw parameterized Npgsql commands, JSONB payloads, and optional transactional relational projection hooks (<c>ADR-046</c>).
/// </summary>
/// <remarks>
/// Enforces durable state persistence via PostgreSQL JSONB storage and atomic <see cref="Revision"/> CAS updates, commits optional <see cref="IProcessProjectionWriter{TState}"/> projections inside the exact same transaction, and preserves crash recovery metadata including recorded compensation logs.
/// </remarks>
/// <typeparam name="TState">The process domain state type.</typeparam>
public sealed class PostgreSqlProcessStore<TState> : IProcessStore<TState>
    where TState : notnull
{
    private const int MaxIdentifierLength = 128;
    private static readonly ActivitySource StoreActivitySource = new("EricksonLopez.Processes", "3.0.0");

    private readonly string _connectionString;
    private readonly string _tableName;
    private readonly string _quotedTableName;
    private readonly IProcessStateSerializer<TState> _serializer;
    private readonly IProcessProjectionWriter<TState>? _projectionWriter;
    private readonly string _getByIdSql;
    private readonly string _getByCorrelationIdSql;
    private readonly string _existsSql;
    private readonly string _insertInitialSql;
    private readonly string _updateExistingSql;
    private readonly AsyncLocal<ConnectionHolder?> _leasedConnection = new();
    private int _connectionOpenCount;

    /// <summary>
    /// Gets the properly double-quoted PostgreSQL table identifier (supporting schema.table qualification).
    /// </summary>
    public string QuotedTableName => _quotedTableName;

    /// <summary>
    /// Gets the total number of physical database connections opened by this store instance.
    /// </summary>
    public int ConnectionOpenCount => Volatile.Read(ref _connectionOpenCount);

    /// <summary>
    /// Initializes a new instance of the <see cref="PostgreSqlProcessStore{TState}"/> class with the specified connection string and serializer.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="serializer">The state serializer instance.</param>
    /// <param name="tableName">The table name for process instances (defaults to <c>process_instances</c>).</param>
    /// <param name="logger">The optional logger instance, or <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connectionString"/>, <paramref name="tableName"/>, or <paramref name="serializer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or white-space, or <paramref name="tableName"/> is not a valid SQL identifier.</exception>
    public PostgreSqlProcessStore(
        string connectionString,
        IProcessStateSerializer<TState> serializer,
        string tableName = "process_instances",
        ILogger<PostgreSqlProcessStore<TState>>? logger = null)
        : this(connectionString, serializer, tableName, logger, projectionWriter: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PostgreSqlProcessStore{TState}"/> class with the specified connection string, serializer, and optional transactional relational projection writer.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="serializer">The state serializer instance.</param>
    /// <param name="tableName">The table name for process instances (defaults to <c>process_instances</c>).</param>
    /// <param name="logger">The optional logger instance, or <see langword="null"/>.</param>
    /// <param name="projectionWriter">The optional relational projection writer invoked inside the exact same PostgreSQL transaction as process state persistence.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connectionString"/>, <paramref name="tableName"/>, or <paramref name="serializer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or white-space, or <paramref name="tableName"/> is not a valid SQL identifier.</exception>
    public PostgreSqlProcessStore(
        string connectionString,
        IProcessStateSerializer<TState> serializer,
        string tableName,
        ILogger<PostgreSqlProcessStore<TState>>? logger,
        IProcessProjectionWriter<TState>? projectionWriter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(serializer);
        _ = logger;

        _quotedTableName = PostgreSqlProcessSchema.ValidateAndQuoteTableName(tableName);
        _connectionString = connectionString;
        _tableName = tableName;
        _serializer = serializer;
        _projectionWriter = projectionWriter;

        _getByIdSql = $"""
            SELECT process_id, process_type, version, status, revision, correlation_id,
                   state_payload, recorded_compensations, created_at, updated_at, completed_at
            FROM {_quotedTableName}
            WHERE process_id = $1;
            """;

        _getByCorrelationIdSql = $"""
            SELECT process_id, process_type, version, status, revision, correlation_id,
                   state_payload, recorded_compensations, created_at, updated_at, completed_at
            FROM {_quotedTableName}
            WHERE correlation_id = $1
            ORDER BY created_at DESC, process_id DESC
            LIMIT 1;
            """;

        _existsSql = $"SELECT 1 FROM {_quotedTableName} WHERE process_id = $1 LIMIT 1;";

        _insertInitialSql = $"""
            INSERT INTO {_quotedTableName} (
                process_id, process_type, version, status, revision, correlation_id,
                state_payload, recorded_compensations, created_at, updated_at, completed_at
            )
            VALUES ($1, $2, $3, $4, $5, $6, $7::jsonb, $8::jsonb, $9, $10, $11)
            ON CONFLICT (process_id) DO NOTHING;
            """;

        _updateExistingSql = $"""
            UPDATE {_quotedTableName}
            SET version = $3,
                status = $4,
                revision = $5,
                state_payload = $7::jsonb,
                recorded_compensations = $8::jsonb,
                updated_at = $10,
                completed_at = $11
            WHERE process_id = $1 AND revision = $12;
            """;
    }

    /// <summary>
    /// Ensures the PostgreSQL process table, correlation index, sweeper status index, and <c>state_payload</c> JSONB GIN index exist.
    /// </summary>
    /// <param name="useJsonbPathOps">When <see langword="true"/>, creates the <c>state_payload</c> GIN index with <c>jsonb_path_ops</c>.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous DDL operation.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) schema creation operation.</returns>
    public ValueTask EnsureSchemaAsync(bool useJsonbPathOps = false, CancellationToken cancellationToken = default) =>
        PostgreSqlProcessSchema.EnsureSchemaAsync(_connectionString, _tableName, useJsonbPathOps, cancellationToken);

    /// <summary>
    /// Enlists subsequent store operations on the current asynchronous execution flow into an externally managed <see cref="NpgsqlConnection"/> and <see cref="NpgsqlTransaction"/>, enabling atomic persistence of process state and transactional outbox messages.
    /// </summary>
    /// <param name="connection">The open PostgreSQL connection.</param>
    /// <param name="transaction">The active PostgreSQL transaction.</param>
    /// <returns>An <see cref="IDisposable"/> that restores the previous ambient connection scope when disposed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="transaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="connection"/> is not in the <see cref="ConnectionState.Open"/> state.</exception>
    public IDisposable BeginTransactionScope(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);

        if (connection.State != ConnectionState.Open)
        {
            throw new ArgumentException("The provided PostgreSQL connection must be open.", nameof(connection));
        }

        var previous = _leasedConnection.Value;
        var holder = new ConnectionHolder
        {
            Connection = connection,
            Transaction = transaction
        };
        _leasedConnection.Value = holder;
        return new ExternalTransactionScope(this, holder, previous);
    }

    /// <inheritdoc />
    public ValueTask<IAsyncDisposable?> BeginConnectionScopeAsync(CancellationToken cancellationToken = default)
    {
        if (_leasedConnection.Value?.Connection is { State: ConnectionState.Open })
        {
            return ValueTask.FromResult<IAsyncDisposable?>(NoOpDisposable.Instance);
        }

        var holder = new ConnectionHolder();
        _leasedConnection.Value = holder;
        return OpenConnectionScopeAsync(holder, cancellationToken);
    }

    private async ValueTask<IAsyncDisposable?> OpenConnectionScopeAsync(ConnectionHolder holder, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(_connectionString);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            Interlocked.Increment(ref _connectionOpenCount);
            holder.Connection = connection;
            return new ConnectionLeaseScope(holder, connection);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async ValueTask<(NpgsqlConnection Connection, NpgsqlTransaction? Transaction, ConnectionHolder? Holder)> AcquireConnectionAsync(CancellationToken cancellationToken)
    {
        var holder = _leasedConnection.Value;
        if (holder?.Connection is { State: ConnectionState.Open } leased)
        {
            if (Interlocked.CompareExchange(ref holder.InUse, 1, 0) == 0)
            {
                return (leased, holder.Transaction, holder);
            }

            if (holder.Transaction is not null)
            {
                throw new InvalidOperationException("Concurrent operations are not supported on a single active PostgreSQL transaction.");
            }
        }

        var connection = new NpgsqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            Interlocked.Increment(ref _connectionOpenCount);
            return (connection, null, null);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static ValueTask ReleaseConnectionAsync(NpgsqlConnection connection, ConnectionHolder? holder)
    {
        if (holder is not null)
        {
            Volatile.Write(ref holder.InUse, 0);
            return ValueTask.CompletedTask;
        }

        return connection.DisposeAsync();
    }

    /// <inheritdoc />
    public async ValueTask<ProcessInstance<TState>?> GetByIdAsync(ProcessId id, CancellationToken cancellationToken = default)
    {
        using var activity = StoreActivitySource.HasListeners()
            ? StoreActivitySource.StartActivity("db.get_by_id", ActivityKind.Client)
            : null;
        if (activity is not null)
        {
            activity.SetTag("db.system", "postgresql");
            activity.SetTag("db.collection.name", _tableName);
            activity.SetTag("process.id", id.Value.ToString());
        }

        var (connection, transaction, holder) = await AcquireConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var command = CreateCommand(_getByIdSql, connection, transaction);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.AddWithValue(NpgsqlDbType.Uuid, id.Value);

                var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        return null;
                    }

                    return MapFromReader(reader);
                }
            }
        }
        finally
        {
            await ReleaseConnectionAsync(connection, holder).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">The underlying value of <paramref name="correlationId"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The underlying value of <paramref name="correlationId"/> is empty, white-space, or exceeds <c>128</c> characters.</exception>
    public async ValueTask<ProcessInstance<TState>?> GetByCorrelationIdAsync(CorrelationId correlationId, CancellationToken cancellationToken = default)
    {
        ValidateIdentifierLength(correlationId.Value, nameof(correlationId));

        var (connection, transaction, holder) = await AcquireConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var command = CreateCommand(_getByCorrelationIdSql, connection, transaction);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.AddWithValue(NpgsqlDbType.Text, correlationId.Value);

                var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        return null;
                    }

                    return MapFromReader(reader);
                }
            }
        }
        finally
        {
            await ReleaseConnectionAsync(connection, holder).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> ExistsAsync(ProcessId id, CancellationToken cancellationToken = default)
    {
        var (connection, transaction, holder) = await AcquireConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ExistsOnConnectionAsync(connection, transaction, id, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await ReleaseConnectionAsync(connection, holder).ConfigureAwait(false);
        }
    }

    private async ValueTask<bool> ExistsOnConnectionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        ProcessId id,
        CancellationToken cancellationToken)
    {
        var command = CreateCommand(_existsSql, connection, transaction);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddWithValue(NpgsqlDbType.Uuid, id.Value);

            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return result is not null;
        }
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> is <see langword="null"/>, or an identifier value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="instance"/> has an empty <see cref="ProcessInstance{TState}.Id"/> or an identifier exceeding <c>128</c> characters.</exception>
    public async ValueTask<ProcessSaveResult> SaveAsync(ProcessInstance<TState> instance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ValidateInstanceIdentifiers(instance);

        using var activity = StoreActivitySource.HasListeners()
            ? StoreActivitySource.StartActivity("db.save", ActivityKind.Client)
            : null;
        if (activity is not null)
        {
            activity.SetTag("db.system", "postgresql");
            activity.SetTag("db.collection.name", _tableName);
            activity.SetTag("process.id", instance.Id.Value.ToString());
            activity.SetTag("process.revision", instance.Revision.Value);
        }

        var payloadBytes = _serializer.Serialize(instance.State);
        var payloadJson = Encoding.UTF8.GetString(payloadBytes);
        var compensationsJson = CompensationStepJsonSerializer.Serialize(instance.RecordedCompensations);

        var (connection, transaction, holder) = await AcquireConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_projectionWriter is not null && transaction is null)
            {
                var localTx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (localTx.ConfigureAwait(false))
                {
                    var txSaveResult = await SaveCoreAsync(connection, localTx, instance, payloadJson, compensationsJson, cancellationToken).ConfigureAwait(false);
                    if (txSaveResult == ProcessSaveResult.Success)
                    {
                        await _projectionWriter.ProjectAsync(instance, connection, localTx, cancellationToken).ConfigureAwait(false);
                        await localTx.CommitAsync(cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await localTx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    }

                    return txSaveResult;
                }
            }

            var saveResult = await SaveCoreAsync(connection, transaction, instance, payloadJson, compensationsJson, cancellationToken).ConfigureAwait(false);
            if (_projectionWriter is not null && transaction is not null && saveResult == ProcessSaveResult.Success)
            {
                await _projectionWriter.ProjectAsync(instance, connection, transaction, cancellationToken).ConfigureAwait(false);
            }

            return saveResult;
        }
        finally
        {
            await ReleaseConnectionAsync(connection, holder).ConfigureAwait(false);
        }
    }

    private ValueTask<ProcessSaveResult> SaveCoreAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        ProcessInstance<TState> instance,
        string payloadJson,
        string compensationsJson,
        CancellationToken cancellationToken)
    {
        if (instance.Revision.Value == 1)
        {
            return InsertInitialAsync(connection, transaction, instance, payloadJson, compensationsJson, cancellationToken);
        }

        return UpdateExistingAsync(connection, transaction, instance, payloadJson, compensationsJson, cancellationToken);
    }

    private async ValueTask<ProcessSaveResult> InsertInitialAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        ProcessInstance<TState> instance,
        string payloadJson,
        string compensationsJson,
        CancellationToken cancellationToken)
    {
        var insertCmd = CreateCommand(_insertInitialSql, connection, transaction);
        await using (insertCmd.ConfigureAwait(false))
        {
            AddParameters(insertCmd, instance, payloadJson, compensationsJson);

            try
            {
                var rows = await insertCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                return rows == 0 ? ProcessSaveResult.ConcurrencyConflict : ProcessSaveResult.Success;
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                return ProcessSaveResult.ConcurrencyConflict;
            }
        }
    }

    private async ValueTask<ProcessSaveResult> UpdateExistingAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        ProcessInstance<TState> instance,
        string payloadJson,
        string compensationsJson,
        CancellationToken cancellationToken)
    {
        var expectedPreviousRevision = instance.Revision.Value - 1;
        var updateCmd = CreateCommand(_updateExistingSql, connection, transaction);
        await using (updateCmd.ConfigureAwait(false))
        {
            AddParameters(updateCmd, instance, payloadJson, compensationsJson);
            updateCmd.Parameters.AddWithValue(NpgsqlDbType.Bigint, expectedPreviousRevision);

            var updatedRows = await updateCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (updatedRows == 0)
            {
                var exists = await ExistsOnConnectionAsync(connection, transaction, instance.Id, cancellationToken).ConfigureAwait(false);
                return exists ? ProcessSaveResult.ConcurrencyConflict : ProcessSaveResult.NotFound;
            }

            return ProcessSaveResult.Success;
        }
    }

    private static NpgsqlCommand CreateCommand(string sql, NpgsqlConnection connection, NpgsqlTransaction? transaction)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command;
    }

    private static void ValidateInstanceIdentifiers(ProcessInstance<TState> instance)
    {
        if (instance.Id.Value == Guid.Empty)
        {
            throw new ArgumentException("Process instance Id cannot be empty.", nameof(instance));
        }

        ValidateIdentifierLength(instance.Type.Value, nameof(instance));
        ValidateIdentifierLength(instance.CorrelationId.Value, nameof(instance));
    }

    private static void ValidateIdentifierLength(string value, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
        if (value.Length > MaxIdentifierLength)
        {
            throw new ArgumentException(
                $"Identifier length {value.Length} exceeds the maximum cross-database storage limit of {MaxIdentifierLength} characters.",
                paramName);
        }
    }

    private static void AddParameters(
        NpgsqlCommand cmd,
        ProcessInstance<TState> instance,
        string payloadJson,
        string compensationsJson)
    {
        cmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, instance.Id.Value);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Text, instance.Type.Value);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Integer, instance.Version.Value);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Integer, (int)instance.Status);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Bigint, instance.Revision.Value);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Text, instance.CorrelationId.Value);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, payloadJson);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, compensationsJson);
        cmd.Parameters.AddWithValue(NpgsqlDbType.TimestampTz, instance.CreatedAt.ToUniversalTime());
        cmd.Parameters.AddWithValue(NpgsqlDbType.TimestampTz, instance.UpdatedAt.ToUniversalTime());
        if (instance.CompletedAt.HasValue)
        {
            cmd.Parameters.AddWithValue(NpgsqlDbType.TimestampTz, instance.CompletedAt.Value.ToUniversalTime());
        }
        else
        {
            cmd.Parameters.AddWithValue(NpgsqlDbType.TimestampTz, DBNull.Value);
        }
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

    private sealed class ConnectionHolder
    {
        public NpgsqlConnection? Connection;
        public NpgsqlTransaction? Transaction;
        public int InUse;
    }

    private sealed class ConnectionLeaseScope(
        ConnectionHolder holder,
        NpgsqlConnection connection) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            holder.Connection = null;
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class ExternalTransactionScope(
        PostgreSqlProcessStore<TState> store,
        ConnectionHolder holder,
        ConnectionHolder? previous) : IDisposable
    {
        public void Dispose()
        {
            holder.Connection = null;
            holder.Transaction = null;
            if (ReferenceEquals(store._leasedConnection.Value, holder))
            {
                store._leasedConnection.Value = previous;
            }
        }
    }

    private sealed class NoOpDisposable : IAsyncDisposable
    {
        public static readonly IAsyncDisposable Instance = new NoOpDisposable();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
