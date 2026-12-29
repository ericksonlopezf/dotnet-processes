// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace EricksonLopez.Processes.Storage.PostgreSql.Tests;

public sealed class PostgreSqlFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine")
        .Build();

    public string ConnectionString => _postgres.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        // Execute canonical schema & GIN index DDL creation once per fixture (ADR-046)
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await PostgreSqlProcessSchema.EnsureSchemaAsync(connection, "process_instances");
    }

    public async Task DisposeAsync()
    {
        await _postgres.DisposeAsync();
    }

    public async Task RestartAsync()
    {
        await _postgres.StopAsync();
        await _postgres.StartAsync();
    }
}
