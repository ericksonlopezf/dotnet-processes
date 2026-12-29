// Copyright © Erickson Lopez. MIT License.
using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;

namespace EricksonLopez.Processes.Storage.PostgreSql;

/// <summary>
/// Generates and applies canonical PostgreSQL DDL for process instance storage, correlation lookup, sweeper status indexing, and JSONB GIN indexing.
/// </summary>
public static partial class PostgreSqlProcessSchema
{
    [GeneratedRegex(@"^[a-zA-Z_][a-zA-Z0-9_]*(\.[a-zA-Z_][a-zA-Z0-9_]*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidSqlIdentifierRegex();

    internal static string ValidateAndQuoteTableName(string tableName)
    {
        ArgumentNullException.ThrowIfNull(tableName);

        if (!ValidSqlIdentifierRegex().IsMatch(tableName))
        {
            throw new ArgumentException(
                $"Invalid table name '{tableName}'. Table names must match ^[a-zA-Z_][a-zA-Z0-9_]*$ or schema.table format.",
                nameof(tableName));
        }

        return string.Join(".", tableName.Split('.').Select(static part => $"\"{part}\""));
    }

    /// <summary>
    /// Generates the PostgreSQL GIN index DDL on the <c>state_payload</c> JSONB column for the specified table.
    /// </summary>
    /// <param name="tableName">The process instances table name (supports optional <c>schema.table</c> qualification).</param>
    /// <param name="useJsonbPathOps">When <see langword="true"/>, creates the GIN index with the <c>jsonb_path_ops</c> operator class for compact containment queries; otherwise uses the default <c>jsonb_ops</c> operator class.</param>
    /// <returns>The idempotent <c>CREATE INDEX IF NOT EXISTS</c> SQL statement.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tableName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tableName"/> is not a valid SQL identifier.</exception>
    public static string GenerateStatePayloadGinIndexDdl(string tableName = "process_instances", bool useJsonbPathOps = false)
    {
        var quotedTableName = ValidateAndQuoteTableName(tableName);
        var safeSuffix = tableName.Replace('.', '_');
        var opClass = useJsonbPathOps ? " jsonb_path_ops" : string.Empty;
        return $"CREATE INDEX IF NOT EXISTS \"idx_{safeSuffix}_state_payload_gin\" ON {quotedTableName} USING GIN (state_payload{opClass});";
    }

    /// <summary>
    /// Generates the complete idempotent PostgreSQL DDL script for the process instances table, unique correlation index, status/updated_at sweeper index, and <c>state_payload</c> JSONB GIN index.
    /// </summary>
    /// <param name="tableName">The process instances table name (supports optional <c>schema.table</c> qualification).</param>
    /// <param name="useJsonbPathOps">When <see langword="true"/>, creates the <c>state_payload</c> GIN index using <c>jsonb_path_ops</c>.</param>
    /// <returns>The complete PostgreSQL DDL script.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tableName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tableName"/> is not a valid SQL identifier.</exception>
    public static string GenerateSchemaDdl(string tableName = "process_instances", bool useJsonbPathOps = false)
    {
        var quotedTableName = ValidateAndQuoteTableName(tableName);
        var safeSuffix = tableName.Replace('.', '_');
        var ginIndexDdl = GenerateStatePayloadGinIndexDdl(tableName, useJsonbPathOps);

        return $"""
            CREATE TABLE IF NOT EXISTS {quotedTableName} (
                process_id UUID PRIMARY KEY,
                process_type TEXT NOT NULL,
                version INT NOT NULL,
                status INT NOT NULL,
                revision BIGINT NOT NULL,
                correlation_id TEXT NOT NULL,
                state_payload JSONB NOT NULL,
                recorded_compensations JSONB NOT NULL DEFAULT '[]'::jsonb,
                created_at TIMESTAMPTZ NOT NULL,
                updated_at TIMESTAMPTZ NOT NULL,
                completed_at TIMESTAMPTZ NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "idx_{safeSuffix}_correlation_id" ON {quotedTableName} (correlation_id);
            CREATE INDEX IF NOT EXISTS "idx_{safeSuffix}_status_updated_at" ON {quotedTableName} (status, updated_at);
            {ginIndexDdl}
            """;
    }

    /// <summary>
    /// Ensures the PostgreSQL process instances table and all required indexes (including the <c>state_payload</c> GIN index) exist.
    /// </summary>
    /// <param name="connection">An open PostgreSQL connection.</param>
    /// <param name="tableName">The process instances table name (supports optional <c>schema.table</c> qualification).</param>
    /// <param name="useJsonbPathOps">When <see langword="true"/>, creates the <c>state_payload</c> GIN index using <c>jsonb_path_ops</c>.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) DDL execution.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tableName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tableName"/> is not a valid SQL identifier.</exception>
    public static async ValueTask EnsureSchemaAsync(
        NpgsqlConnection connection,
        string tableName = "process_instances",
        bool useJsonbPathOps = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var ddl = GenerateSchemaDdl(tableName, useJsonbPathOps);

        var cmd = connection.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.CommandText = ddl;
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Opens a PostgreSQL connection and ensures the process instances table and all required indexes (including the <c>state_payload</c> GIN index) exist.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="tableName">The process instances table name (supports optional <c>schema.table</c> qualification).</param>
    /// <param name="useJsonbPathOps">When <see langword="true"/>, creates the <c>state_payload</c> GIN index using <c>jsonb_path_ops</c>.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) DDL execution.</returns>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is <see langword="null"/> or white-space, or <paramref name="tableName"/> is invalid.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="tableName"/> is <see langword="null"/>.</exception>
    public static async ValueTask EnsureSchemaAsync(
        string connectionString,
        string tableName = "process_instances",
        bool useJsonbPathOps = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var ddl = GenerateSchemaDdl(tableName, useJsonbPathOps);

        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var cmd = connection.CreateCommand();
            await using (cmd.ConfigureAwait(false))
            {
                cmd.CommandText = ddl;
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
