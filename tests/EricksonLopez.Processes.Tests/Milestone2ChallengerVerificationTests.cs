// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Storage.MariaDb;
using EricksonLopez.Processes.Storage.MySql;
using EricksonLopez.Processes.Storage.Oracle;
using EricksonLopez.Processes.Storage.PostgreSql;
using EricksonLopez.Processes.Storage.Sqlite;
using EricksonLopez.Processes.Storage.SqlServer;
using EricksonLopez.Processes.SystemTextJson;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Tests;

[Trait("Category", "Unit")]
public sealed class Milestone2ChallengerVerificationTests
{
    [Fact]
    public void SEC01_EmpiricalVerification_RecordProcessFailed_EmitsBoundedCategoryAndNeverLeaksSecretsInMetricTags()
    {
        // ARRANGE: Setup MeterListener for "EricksonLopez.Processes"
        using var meterListener = new MeterListener();
        var recordedMeasurements = new List<KeyValuePair<string, object?>>();

        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "EricksonLopez.Processes" && instrument.Name == "processes.failed")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };

        meterListener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) =>
        {
            foreach (var tag in tags)
            {
                recordedMeasurements.Add(tag);
            }
        });

        meterListener.Start();

        var sensitiveReason = "Database failure: Connection failed with connection string 'Server=prod-db;User Id=sa;Password=SuperSecretPass123;'";

        // ACT
        ProcessDiagnostics.RecordProcessFailed("OrderSaga", 1, sensitiveReason);

        // ASSERT: SEC-01 Remediated — raw error.reason is never emitted as a metric tag, and bounded error.category is used instead
        recordedMeasurements.Should().NotContain(t => t.Key == "error.reason");
        recordedMeasurements.Should().NotContain(t => t.Value != null && t.Value.ToString()!.Contains("SuperSecretPass123", StringComparison.Ordinal));
        recordedMeasurements.Should().Contain(t => t.Key == "error.category" && (string)t.Value! == "Database");
        recordedMeasurements.Should().Contain(t => t.Key == "error.type" && (string)t.Value! == "Database");
    }

    [Fact]
    public void CONC02_EmpiricalVerification_ProcessCoordinator_DefaultsToExponentialBackoffWithCryptographicJitter()
    {
        // ARRANGE: Create ProcessCoordinator with default options (null backoffStrategy)
        var store = Substitute.For<IProcessStore<AuditState>>();
        var coordinator = new ProcessCoordinator<AuditState>(store);

        // ACT: Retrieve private _backoffStrategy via reflection
        var backoffField = typeof(ProcessCoordinator<AuditState>).GetField("_backoffStrategy", BindingFlags.NonPublic | BindingFlags.Instance);
        backoffField.Should().NotBeNull("ProcessCoordinator must possess private field _backoffStrategy");
        var strategy = (Func<int, TimeSpan>)backoffField!.GetValue(coordinator)!;

        // ASSERT: Uses exponential backoff with cryptographic jitter by default
        var delays = Enumerable.Range(0, 50).Select(_ => strategy(1).TotalMilliseconds).ToList();
        delays.Distinct().Count().Should().BeGreaterThan(1, "CONC-02 REMEDIATED: Default backoff strategy uses cryptographic PRNG jitter");
        delays.Should().AllSatisfy(ms => ms.Should().BeInRange(100, 149));
    }

    [Theory]
    [InlineData("ProcessInstances; DROP TABLE Users; --")]
    [InlineData("ProcessInstances' OR '1'='1")]
    [InlineData("ProcessInstances--")]
    [InlineData("Process-Instances")]
    [InlineData("123ProcessInstances")]
    [InlineData("dbo..ProcessInstances")]
    [InlineData(".ProcessInstances")]
    [InlineData("dbo.ProcessInstances.")]
    public void Storage_AllSixStores_RejectInvalidIdentifiers(string invalidTableName)
    {
        var serializer = new SystemTextJsonProcessStateSerializer<AuditState>(AuditJsonContext.Default.AuditState);
        const string connStr = "Data Source=test;User=test;Password=test;";

        // Sqlite
        var actSqlite = () => new SqliteProcessStore<AuditState>("Data Source=:memory:", serializer, invalidTableName);
        actSqlite.Should().Throw<ArgumentException>();

        // SqlServer
        var actSqlServer = () => new SqlServerProcessStore<AuditState>(connStr, serializer, invalidTableName);
        actSqlServer.Should().Throw<ArgumentException>();

        // PostgreSql
        var actPostgres = () => new PostgreSqlProcessStore<AuditState>(connStr, serializer, invalidTableName);
        actPostgres.Should().Throw<ArgumentException>();

        // MySql
        var actMySql = () => new MySqlProcessStore<AuditState>(connStr, serializer, invalidTableName);
        actMySql.Should().Throw<ArgumentException>();

        // MariaDb
        var actMariaDb = () => new MariaDbProcessStore<AuditState>(connStr, serializer, invalidTableName);
        actMariaDb.Should().Throw<ArgumentException>();

        // Oracle
        var actOracle = () => new OracleProcessStore<AuditState>(connStr, serializer, invalidTableName);
        actOracle.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("dbo.ProcessInstances")]
    [InlineData("sales_schema.process_instances")]
    public void Storage_AllSixStores_AcceptSchemaQualifiedIdentifiers(string schemaQualifiedTableName)
    {
        var serializer = new SystemTextJsonProcessStateSerializer<AuditState>(AuditJsonContext.Default.AuditState);
        const string connStr = "Data Source=test;User=test;Password=test;";

        var actSqlite = () => new SqliteProcessStore<AuditState>("Data Source=:memory:", serializer, schemaQualifiedTableName);
        actSqlite.Should().NotThrow();

        var actSqlServer = () => new SqlServerProcessStore<AuditState>(connStr, serializer, schemaQualifiedTableName);
        actSqlServer.Should().NotThrow();

        var actPostgres = () => new PostgreSqlProcessStore<AuditState>(connStr, serializer, schemaQualifiedTableName);
        actPostgres.Should().NotThrow();

        var actMySql = () => new MySqlProcessStore<AuditState>(connStr, serializer, schemaQualifiedTableName);
        actMySql.Should().NotThrow();

        var actMariaDb = () => new MariaDbProcessStore<AuditState>(connStr, serializer, schemaQualifiedTableName);
        actMariaDb.Should().NotThrow();

        var actOracle = () => new OracleProcessStore<AuditState>(connStr, serializer, schemaQualifiedTableName);
        actOracle.Should().NotThrow();
    }

    [Fact]
    public void OS_ProcessReality_ZeroOccurrencesOfSystemDiagnosticsProcessInSrc()
    {
        // Find src directory relative to test assembly
        var currentDir = AppContext.BaseDirectory;
        var srcDir = Path.GetFullPath(Path.Combine(currentDir, "../../../../../src"));
        Directory.Exists(srcDir).Should().BeTrue($"src directory must exist at {srcDir}");

        var csFiles = Directory.GetFiles(srcDir, "*.cs", SearchOption.AllDirectories);
        csFiles.Length.Should().BeGreaterThan(50, "Should scan substantial production codebase");

        var processMatches = new List<string>();
        var startInfoMatches = new List<string>();
        var envMatches = new List<string>();

        foreach (var file in csFiles)
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.Contains("System.Diagnostics.Process", StringComparison.Ordinal))
                {
                    processMatches.Add($"{Path.GetFileName(file)}:{i + 1}: {line.Trim()}");
                }
                if (line.Contains("ProcessStartInfo", StringComparison.Ordinal))
                {
                    startInfoMatches.Add($"{Path.GetFileName(file)}:{i + 1}: {line.Trim()}");
                }
                if (line.Contains("Environment.", StringComparison.Ordinal))
                {
                    envMatches.Add($"{Path.GetFileName(file)}:{i + 1}: {line.Trim()}");
                }
            }
        }

        processMatches.Should().BeEmpty("Zero references to System.Diagnostics.Process allowed in production src/");
        startInfoMatches.Should().BeEmpty("Zero references to ProcessStartInfo allowed in production src/");
        envMatches.Should().BeEmpty("Zero references to Environment.* allowed in production src/");
    }
}
