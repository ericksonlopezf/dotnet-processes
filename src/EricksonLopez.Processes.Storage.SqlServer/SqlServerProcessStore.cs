// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EricksonLopez.Processes.Storage.SqlServer;

/// <summary>
/// Provides a SQL Server implementation of <see cref="IProcessStore{TState}"/> using raw parameterized SqlClient commands and serialized JSON payloads.
/// </summary>
/// <typeparam name="TState">The process domain state type.</typeparam>
[SuppressMessage("Security", "S2077:A formatted SQL query is vulnerable to SQL injection", Justification = "Table name is validated and injected via configuration")]
public sealed partial class SqlServerProcessStore<TState> : IProcessStore<TState>
    where TState : notnull
{
    private const int MaxIdentifierLength = 128;
    private static readonly ActivitySource StoreActivitySource = new("EricksonLopez.Processes", "3.0.0");

    [GeneratedRegex(@"^[a-zA-Z_][a-zA-Z0-9_]*(\.[a-zA-Z_][a-zA-Z0-9_]*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidSqlIdentifierRegex();

    private readonly string _connectionString;
    private readonly string _tableName;
    private readonly string _quotedTableName;
    private readonly IProcessStateSerializer<TState> _serializer;
    private readonly string _getByIdSql;
    private readonly string _getByCorrelationIdSql;
    private readonly string _existsSql;
    private readonly string _insertInitialSql;
    private readonly string _updateExistingSql;
    private readonly AsyncLocal<ConnectionHolder?> _leasedConnection = new();
    private int _connectionOpenCount;

    /// <summary>
    /// Gets the properly bracket-quoted SQL Server table identifier (supporting schema.table qualification).
    /// </summary>
    public string QuotedTableName => _quotedTableName;

    /// <summary>
    /// Gets the total number of physical database connections opened by this store instance.
    /// </summary>
    public int ConnectionOpenCount => Volatile.Read(ref _connectionOpenCount);

    /// <summary>
    /// Initializes a new instance of the <see cref="SqlServerProcessStore{TState}"/> class with the specified connection string and serializer.
    /// </summary>
    /// <param name="connectionString">The SQL Server connection string.</param>
    /// <param name="serializer">The state serializer instance.</param>
    /// <param name="tableName">The table name for process instances (defaults to <c>ProcessInstances</c>).</param>
    /// <param name="logger">The optional logger instance, or <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connectionString"/>, <paramref name="tableName"/>, or <paramref name="serializer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or white-space, or <paramref name="tableName"/> is not a valid SQL identifier.</exception>
    public SqlServerProcessStore(
        string connectionString,
        IProcessStateSerializer<TState> serializer,
        string tableName = "ProcessInstances",
        ILogger<SqlServerProcessStore<TState>>? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(tableName);
        ArgumentNullException.ThrowIfNull(serializer);

        if (!ValidSqlIdentifierRegex().IsMatch(tableName))
        {
            throw new ArgumentException($"Invalid table name '{tableName}'. Table names must match ^[a-zA-Z_][a-zA-Z0-9_]*$ or schema.table format.", nameof(tableName));
        }

        _ = SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration(
            connectionString,
            logger ?? NullLogger<SqlServerProcessStore<TState>>.Instance);

        _connectionString = connectionString;
        _tableName = tableName;
        _quotedTableName = string.Join(".", tableName.Split('.').Select(static part => $"[{part}]"));
        _serializer = serializer;
        _getByIdSql = $"""
            SELECT ProcessId, ProcessType, Version, Status, Revision, CorrelationId,
                   StatePayload, RecordedCompensations, CreatedAt, UpdatedAt, CompletedAt
            FROM {_quotedTableName}
            WHERE ProcessId = @ProcessId;
            """;
        _getByCorrelationIdSql = $"""
            SELECT TOP(1) ProcessId, ProcessType, Version, Status, Revision, CorrelationId,
                   StatePayload, RecordedCompensations, CreatedAt, UpdatedAt, CompletedAt
            FROM {_quotedTableName}
            WHERE CorrelationId = @CorrelationId
            ORDER BY CreatedAt DESC, ProcessId DESC;
            """;
        _existsSql = $"SELECT 1 FROM {_quotedTableName} WHERE ProcessId = @ProcessId;";
        _insertInitialSql = $"""
            IF NOT EXISTS (SELECT 1 FROM {_quotedTableName} WITH (UPDLOCK, HOLDLOCK) WHERE ProcessId = @ProcessId)
            BEGIN
                INSERT INTO {_quotedTableName} (
                    ProcessId, ProcessType, Version, Status, Revision, CorrelationId,
                    StatePayload, RecordedCompensations, CreatedAt, UpdatedAt, CompletedAt
                )
                VALUES (
                    @ProcessId, @ProcessType, @Version, @Status, @Revision, @CorrelationId,
                    @StatePayload, @RecordedCompensations, @CreatedAt, @UpdatedAt, @CompletedAt
                );
            END
            """;
        _updateExistingSql = $"""
            UPDATE {_quotedTableName}
            SET Version = @Version,
                Status = @Status,
                Revision = @Revision,
                StatePayload = @StatePayload,
                RecordedCompensations = @RecordedCompensations,
                UpdatedAt = @UpdatedAt,
                CompletedAt = @CompletedAt
            WHERE ProcessId = @ProcessId AND Revision = @ExpectedRevision;
            """;
    }

    /// <summary>
    /// Enlists subsequent store operations on the current asynchronous execution flow into an externally managed <see cref="SqlConnection"/> and <see cref="SqlTransaction"/>, enabling atomic persistence of process state and transactional outbox messages.
    /// </summary>
    /// <param name="connection">The open SQL Server connection.</param>
    /// <param name="transaction">The active SQL Server transaction.</param>
    /// <returns>An <see cref="IDisposable"/> that restores the previous ambient connection scope when disposed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="transaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="connection"/> is not in the <see cref="ConnectionState.Open"/> state.</exception>
    public IDisposable BeginTransactionScope(SqlConnection connection, SqlTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);

        if (connection.State != ConnectionState.Open)
        {
            throw new ArgumentException("The provided SQL Server connection must be open.", nameof(connection));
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
        var connection = new SqlConnection(_connectionString);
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

    private async ValueTask<(SqlConnection Connection, SqlTransaction? Transaction, ConnectionHolder? Holder)> AcquireConnectionAsync(CancellationToken cancellationToken)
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
                throw new InvalidOperationException("Concurrent operations are not supported on a single active SQL Server transaction.");
            }
        }

        var connection = new SqlConnection(_connectionString);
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

    private static ValueTask ReleaseConnectionAsync(SqlConnection connection, ConnectionHolder? holder)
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
            activity.SetTag("db.system", "mssql");
            activity.SetTag("db.collection.name", _tableName);
            activity.SetTag("process.id", id.Value.ToString());
        }

        var (connection, transaction, holder) = await AcquireConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var command = CreateCommand(_getByIdSql, connection, transaction);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.Add("@ProcessId", SqlDbType.UniqueIdentifier).Value = id.Value;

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
                command.Parameters.Add("@CorrelationId", SqlDbType.NVarChar, MaxIdentifierLength).Value = correlationId.Value;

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
        SqlConnection connection,
        SqlTransaction? transaction,
        ProcessId id,
        CancellationToken cancellationToken)
    {
        var command = CreateCommand(_existsSql, connection, transaction);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.Add("@ProcessId", SqlDbType.UniqueIdentifier).Value = id.Value;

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
            activity.SetTag("db.system", "mssql");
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
            if (instance.Revision.Value == 1)
            {
                return await InsertInitialAsync(connection, transaction, instance, payloadJson, compensationsJson, cancellationToken).ConfigureAwait(false);
            }

            return await UpdateExistingAsync(connection, transaction, instance, payloadJson, compensationsJson, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await ReleaseConnectionAsync(connection, holder).ConfigureAwait(false);
        }
    }

    private async ValueTask<ProcessSaveResult> InsertInitialAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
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
                return rows == 1 ? ProcessSaveResult.Success : ProcessSaveResult.ConcurrencyConflict;
            }
            catch (SqlException ex) when (ex.Number is 2627 or 2601)
            {
                return ProcessSaveResult.ConcurrencyConflict;
            }
        }
    }

    private async ValueTask<ProcessSaveResult> UpdateExistingAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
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
            updateCmd.Parameters.Add("@ExpectedRevision", SqlDbType.BigInt).Value = expectedPreviousRevision;

            var updatedRows = await updateCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (updatedRows <= 0)
            {
                var exists = await ExistsOnConnectionAsync(connection, transaction, instance.Id, cancellationToken).ConfigureAwait(false);
                return exists ? ProcessSaveResult.ConcurrencyConflict : ProcessSaveResult.NotFound;
            }

            return ProcessSaveResult.Success;
        }
    }

    private static SqlCommand CreateCommand(string sql, SqlConnection connection, SqlTransaction? transaction)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        if (transaction is not null)
        {
            command.Transaction = transaction;
        }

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
        SqlCommand cmd,
        ProcessInstance<TState> instance,
        string payloadJson,
        string compensationsJson)
    {
        cmd.Parameters.Add("@ProcessId", SqlDbType.UniqueIdentifier).Value = instance.Id.Value;
        cmd.Parameters.Add("@ProcessType", SqlDbType.NVarChar, MaxIdentifierLength).Value = instance.Type.Value;
        cmd.Parameters.Add("@Version", SqlDbType.Int).Value = instance.Version.Value;
        cmd.Parameters.Add("@Status", SqlDbType.Int).Value = (int)instance.Status;
        cmd.Parameters.Add("@Revision", SqlDbType.BigInt).Value = instance.Revision.Value;
        cmd.Parameters.Add("@CorrelationId", SqlDbType.NVarChar, MaxIdentifierLength).Value = instance.CorrelationId.Value;
        cmd.Parameters.Add("@StatePayload", SqlDbType.NVarChar, -1).Value = payloadJson;
        cmd.Parameters.Add("@RecordedCompensations", SqlDbType.NVarChar, -1).Value = compensationsJson;
        cmd.Parameters.Add("@CreatedAt", SqlDbType.DateTimeOffset).Value = instance.CreatedAt;
        cmd.Parameters.Add("@UpdatedAt", SqlDbType.DateTimeOffset).Value = instance.UpdatedAt;
        if (instance.CompletedAt.HasValue)
        {
            cmd.Parameters.Add("@CompletedAt", SqlDbType.DateTimeOffset).Value = instance.CompletedAt.Value;
        }
        else
        {
            cmd.Parameters.Add("@CompletedAt", SqlDbType.DateTimeOffset).Value = DBNull.Value;
        }
    }

    private ProcessInstance<TState> MapFromReader(SqlDataReader reader)
    {
        var id = new ProcessId(reader.GetGuid(0));
        var type = ProcessType.From(reader.GetString(1));
        var version = new ProcessVersion(reader.GetInt32(2));
        var status = (ProcessStatus)reader.GetInt32(3);
        var revision = Revision.From(reader.GetInt64(4));
        var correlationId = CorrelationId.From(reader.GetString(5));
        var jsonPayload = reader.GetString(6);
        var compensationsJson = reader.IsDBNull(7) ? "[]" : reader.GetString(7);
        var createdAt = reader.GetDateTimeOffset(8);
        var updatedAt = reader.GetDateTimeOffset(9);
        var completedAt = reader.IsDBNull(10) ? (DateTimeOffset?)null : reader.GetDateTimeOffset(10);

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
        public SqlConnection? Connection;
        public SqlTransaction? Transaction;
        public int InUse;
    }

    private sealed class ConnectionLeaseScope(
        ConnectionHolder holder,
        SqlConnection connection) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            holder.Connection = null;
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class ExternalTransactionScope(
        SqlServerProcessStore<TState> store,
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
