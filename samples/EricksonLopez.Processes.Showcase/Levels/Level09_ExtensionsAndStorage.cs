// Copyright © Erickson Lopez. MIT License.
using System;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Events;
using EricksonLopez.Processes.Storage.MariaDb;
using EricksonLopez.Processes.Storage.MySql;
using EricksonLopez.Processes.Storage.Oracle;
using EricksonLopez.Processes.Storage.PostgreSql;
using EricksonLopez.Processes.Storage.Sqlite;
using EricksonLopez.Processes.Storage.SqlServer;
using EricksonLopez.Processes.SystemTextJson;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using EventsCausationId = EricksonLopez.Events.Identifiers.CausationId;
using EventsCorrelationId = EricksonLopez.Events.Identifiers.CorrelationId;

namespace EricksonLopez.Processes.Showcase.Levels;

public sealed partial class Level09_ExtensionsAndStorage : ILevel
{
    public int LevelNumber => 9;
    public string Title => "Official Satellite Packages & Multi-Database Storage";

    public async Task RunAsync()
    {
        Console.WriteLine("=== LEVEL 09: SATELLITE PACKAGES & MULTI-DATABASE STORAGE ===");

        var serializer = new SystemTextJsonProcessStateSerializer<SampleStorageState>(
            Level09JsonContext.Default.SampleStorageState);

        // 1. Register all 6 official RDBMS storage providers + PostgreSQL projection writer & sweeper
        var pgServices = new ServiceCollection();
        pgServices.AddSingleton<IProcessStateSerializer<SampleStorageState>>(serializer);
        pgServices.AddPostgreSqlProcessProjectionWriter<SampleStorageState, SampleProjectionWriter>();
        pgServices.AddPostgreSqlProcessStore<SampleStorageState>(
            "Host=localhost;Database=processes_pg;Username=processes_app",
            tableName: "public.process_instances");
        pgServices.AddPostgreSqlProcessSweeper<SampleStorageState>(
            "Host=localhost;Database=processes_pg;Username=processes_app",
            opts =>
            {
                opts.TableName = "public.process_instances";
                opts.StaleThreshold = TimeSpan.FromMinutes(10);
                opts.SweepInterval = TimeSpan.FromSeconds(15);
                opts.BatchSize = 250;
                opts.TargetStatuses = [ProcessStatus.Running, ProcessStatus.Compensating];
                opts.AdvisoryLockKey = PostgreSqlProcessSweeper<SampleStorageState>.ComputeAdvisoryLockKey("public.process_instances");
            });
        using var pgProvider = pgServices.BuildServiceProvider();
        var pgStore = (PostgreSqlProcessStore<SampleStorageState>)pgProvider.GetRequiredService<IProcessStore<SampleStorageState>>();
        var pgSweeper = pgProvider.GetRequiredService<PostgreSqlProcessSweeper<SampleStorageState>>();

        var sqlServerServices = new ServiceCollection();
        sqlServerServices.AddSingleton<IProcessStateSerializer<SampleStorageState>>(serializer);
        sqlServerServices.AddSqlServerProcessStore<SampleStorageState>("Server=localhost,1433;Database=processes_sql;Encrypt=True;TrustServerCertificate=True;");

        var mySqlServices = new ServiceCollection();
        mySqlServices.AddSingleton<IProcessStateSerializer<SampleStorageState>>(serializer);
        mySqlServices.AddMySqlProcessStore<SampleStorageState>("Server=localhost;Port=3306;Database=processes_mysql;Uid=processes_app;");

        var mariaDbServices = new ServiceCollection();
        mariaDbServices.AddSingleton<IProcessStateSerializer<SampleStorageState>>(serializer);
        mariaDbServices.AddMariaDbProcessStore<SampleStorageState>("Server=localhost;Port=3306;Database=processes_mariadb;Uid=processes_app;");

        var oracleServices = new ServiceCollection();
        oracleServices.AddSingleton<IProcessStateSerializer<SampleStorageState>>(serializer);
        oracleServices.AddOracleProcessStore<SampleStorageState>("Data Source=localhost:1521/XEPDB1;User Id=processes_app;");

        // 2. PostgreSQL Schema DDL & GIN index generation + advisory lock key
        var ddl = PostgreSqlProcessSchema.GenerateSchemaDdl("public.process_instances", useJsonbPathOps: true);
        var ginDdl = PostgreSqlProcessSchema.GenerateStatePayloadGinIndexDdl("public.process_instances", useJsonbPathOps: false);
        Console.WriteLine($"  PostgreSQL -> Table={pgStore.QuotedTableName}, LockKey={pgSweeper.AdvisoryLockKey}, DDL Length={ddl.Length}, GIN={ginDdl.Contains("USING GIN", StringComparison.Ordinal)}");

        // 3. Real Autonomous SQLite In-Memory Execution (shared in-memory cache + BeginTransactionScope)
        const string sqliteConnStr = "Data Source=file:showcase_l09?mode=memory&cache=shared";
        var sqliteOptions = new SqliteStorageOptions
        {
            ConnectionString = sqliteConnStr,
            TableName = "ProcessInstances"
        };
        var validatedConn = sqliteOptions.Validate();
        _ = SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=:memory:");

        var sqlServerOpts = new SqlServerStorageOptions
        {
            ConnectionString = "Server=localhost,1433;Database=processes_sql;Encrypt=True;TrustServerCertificate=False;",
            TableName = "ProcessInstances"
        };
        var tlsWarning = SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration(sqlServerOpts.ConnectionString, logger: null, simulateNonWindows: true);
        Console.WriteLine($"  SqlServer TLS Diagnostic Warning={tlsWarning}, Sqlite Options Validated='{validatedConn}'");

        await using var anchorConn = new SqliteConnection(validatedConn);
        await anchorConn.OpenAsync();
        await using (var ddlCmd = anchorConn.CreateCommand())
        {
            ddlCmd.CommandText = """
                CREATE TABLE IF NOT EXISTS "ProcessInstances" (
                    ProcessId TEXT PRIMARY KEY,
                    ProcessType TEXT NOT NULL,
                    Version INTEGER NOT NULL,
                    Status INTEGER NOT NULL,
                    Revision INTEGER NOT NULL,
                    CorrelationId TEXT NOT NULL,
                    StatePayload TEXT NOT NULL,
                    RecordedCompensations TEXT NOT NULL DEFAULT '[]',
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL,
                    CompletedAt TEXT NULL
                );
                CREATE UNIQUE INDEX IF NOT EXISTS IX_ProcessInstances_CorrelationId ON "ProcessInstances" (CorrelationId);
                """;
            await ddlCmd.ExecuteNonQueryAsync();
        }

        var sqliteServices = new ServiceCollection();
        sqliteServices.AddSingleton<IProcessStateSerializer<SampleStorageState>>(serializer);
        sqliteServices.AddSqliteProcessStore<SampleStorageState>(validatedConn, sqliteOptions.TableName);
        using var sqliteProvider = sqliteServices.BuildServiceProvider();
        var sqliteStore = (SqliteProcessStore<SampleStorageState>)sqliteProvider.GetRequiredService<IProcessStore<SampleStorageState>>();
        var sqliteCoordinator = new ProcessCoordinator<SampleStorageState>(sqliteStore);

        var entityGuid = Guid.NewGuid();
        await using (var txConn = new SqliteConnection(validatedConn))
        {
            await txConn.OpenAsync();
            await using var tx = (SqliteTransaction)await txConn.BeginTransactionAsync();
            using (sqliteStore.BeginTransactionScope(txConn, tx))
            {
                var exec = await sqliteCoordinator.StartAsync(
                    new StorageSampleProcess(),
                    new StorageSampleCorrelation(),
                    new StorageSampleEvent(entityGuid, "SQLite-InMemory-Verified"),
                    e => new SampleStorageState(e.EntityId.ToString(), e.Payload));
                Console.WriteLine($"  SQLite Tx Execution -> IsSuccess={exec.IsSuccess}, Status={exec.Instance.Status}, Revision={exec.Instance.Revision.Value}");
            }

            await tx.CommitAsync();
        }

        var loadedById = await sqliteStore.GetByIdAsync(ProcessId.From(entityGuid));
        var loadedByCorr = await sqliteStore.GetByCorrelationIdAsync(CorrelationId.From(entityGuid.ToString()));
        var exists = await sqliteStore.ExistsAsync(ProcessId.From(entityGuid));
        Console.WriteLine($"  SQLite ReadBack -> Found={loadedById is not null}, CorrMatch={loadedByCorr?.Id == loadedById?.Id}, Exists={exists}, Opens={sqliteStore.ConnectionOpenCount}");

        // 4. Cross-Library Identifier Extensions (Processes <-> Events)
        var procCorr = CorrelationId.From("TX-CORR-67890");
        EventsCorrelationId evtCorr = procCorr.ToEventsCorrelationId();
        CorrelationId roundCorr = evtCorr.ToProcessesCorrelationId();

        var procCause = CausationId.From("CAUSE-98765");
        EventsCausationId evtCause = procCause.ToEventsCausationId();
        CausationId roundCause = evtCause.ToProcessesCausationId();
        Console.WriteLine($"  Identifier Bridging -> CorrMatch={procCorr == roundCorr}, CauseMatch={procCause == roundCause}");
    }

    public sealed record SampleStorageState(string EntityId, string Data) : IProcessState;
    public sealed record StorageSampleEvent(Guid EntityId, string Payload);

    [JsonSerializable(typeof(SampleStorageState))]
    internal sealed partial class Level09JsonContext : JsonSerializerContext
    {
    }

    public sealed class StorageSampleProcess :
        IProcess<SampleStorageState>,
        IProcessHandler<SampleStorageState, StorageSampleEvent>
    {
        public ProcessType Type => ProcessType.From("storage.sample");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<SampleStorageState>> HandleAsync(
            SampleStorageState state,
            StorageSampleEvent eventMessage,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<SampleStorageState>.Complete(state with { Data = eventMessage.Payload }));
    }

    public sealed class StorageSampleCorrelation : IProcessCorrelation<StorageSampleEvent>
    {
        public ProcessId ExtractProcessId(StorageSampleEvent @event) => ProcessId.From(@event.EntityId);
        public CorrelationId ExtractCorrelationId(StorageSampleEvent @event) => CorrelationId.From(@event.EntityId.ToString());
    }

    public sealed class SampleProjectionWriter : IProcessProjectionWriter<SampleStorageState>
    {
        public ValueTask ProjectAsync(
            ProcessInstance<SampleStorageState> instance,
            NpgsqlConnection connection,
            NpgsqlTransaction transaction,
            CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }
}
