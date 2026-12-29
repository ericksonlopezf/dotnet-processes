// Copyright © Erickson Lopez. MIT License.
using System;
using System.IO;
using AwesomeAssertions;
using EricksonLopez.Processes.Storage.Sqlite;
using Xunit;

namespace EricksonLopez.Processes.Storage.Sqlite.Tests;

public sealed class SqliteForensicSecurityAndConcurrencyTests
{
    [Fact]
    public void SEC_CWE22_SanitizeAndValidatePath_BlocksModeMemorySubstringFilenameBypass()
    {
        var allowedRoot = Path.Combine(Path.GetTempPath(), $"sqlite_sec_{Guid.NewGuid():N}");

        Action act = () => SqliteStorageSecurityValidator.SanitizeAndValidatePath(
            "Data Source=file:../../outside/mode=memory_evil.db",
            allowedRoot);

        act.Should().Throw<UnauthorizedAccessException>(
            "a filename merely containing the substring 'mode=memory' must never bypass CWE-22 directory containment");
    }

    [Fact]
    public void SEC_CWE22_SanitizeAndValidatePath_BlocksPercentEncodedDotDotFileUriEscape_And_AllowsValidFileTripleSlashUri()
    {
        var allowedRoot = Path.Combine(Path.GetTempPath(), $"sqlite_sec_{Guid.NewGuid():N}");
        var normalizedRoot = Path.GetFullPath(allowedRoot).Replace('\\', '/');

        // 1. Valid RFC 8089 file:/// URI inside allowedRoot must be accepted
        var validUri = $"Data Source=file:///{normalizedRoot.TrimStart('/')}/valid.db";
        SqliteStorageSecurityValidator.SanitizeAndValidatePath(validUri, allowedRoot)
            .Should().NotBeNullOrWhiteSpace();

        // 2. Percent-encoded .. (%2e%2e) in file: path must be unescaped and blocked
        Action escapedAct = () => SqliteStorageSecurityValidator.SanitizeAndValidatePath(
            $"Data Source=file:{normalizedRoot}/%2e%2e/escaped_secret.db",
            allowedRoot);

        escapedAct.Should().Throw<UnauthorizedAccessException>(
            "percent-encoded '../' segments in file: URIs must be URI-unescaped before path containment checks");
    }

    [Fact]
    public void SEC_CWE22_SanitizeAndValidatePath_MalformedConnectionString_FailsClosedInsteadOfReturningRawInput()
    {
        var allowedRoot = Path.Combine(Path.GetTempPath(), $"sqlite_sec_{Guid.NewGuid():N}");

        Action act = () => SqliteStorageSecurityValidator.SanitizeAndValidatePath(
            "InvalidKeywordWithoutEquals;Data Source=../../outside.db",
            allowedRoot);

        act.Should().Throw<ArgumentException>(
            "malformed connection strings must fail closed rather than returning unvalidated input");
    }

    [Fact]
    public async System.Threading.Tasks.Task SqliteStorageOptions_TransactionScope_ParallelConnectionScope_AndActiveTracing_AreVerified()
    {
        var opt = new SqliteStorageOptions
        {
            ConnectionString = "Data Source=:memory:",
            TableName = "ProcessInstances",
            AllowedRootDirectory = Path.GetTempPath()
        };
        opt.ConnectionString.Should().Be("Data Source=:memory:");
        opt.TableName.Should().Be("ProcessInstances");
        opt.AllowedRootDirectory.Should().NotBeEmpty();
        opt.Validate().Should().NotBeNullOrWhiteSpace();

        Action nullByteAct = () => SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=bad\0file.db", Path.GetTempPath());
        nullByteAct.Should().Throw<ArgumentException>();

        Action remoteHostAct = () => SqliteStorageSecurityValidator.SanitizeAndValidatePath("Data Source=file://evil.host/share/db.sqlite", Path.GetTempPath());
        remoteHostAct.Should().Throw<UnauthorizedAccessException>();

        var recordedSpans = new System.Collections.Concurrent.ConcurrentBag<System.Diagnostics.Activity>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name == "EricksonLopez.Processes",
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => recordedSpans.Add(a)
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);

        var tempDb = Path.Combine(Path.GetTempPath(), $"sqlite_forensic_{Guid.NewGuid():N}.db");
        try
        {
            var connStr = $"Data Source={tempDb}";
            var serializer = new EricksonLopez.Processes.SystemTextJson.SystemTextJsonProcessStateSerializer<SampleOrderState>(
                SqliteTestJsonContext.Default.SampleOrderState);
            var store = new SqliteProcessStore<SampleOrderState>(connStr, serializer);

            await using var openConn = new Microsoft.Data.Sqlite.SqliteConnection(connStr);
            await openConn.OpenAsync();
            const string ddl = """
                CREATE TABLE IF NOT EXISTS ProcessInstances (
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
                """;
            await using (var createCmd = new Microsoft.Data.Sqlite.SqliteCommand(ddl, openConn))
            {
                await createCmd.ExecuteNonQueryAsync();
            }

            await using var tx = (Microsoft.Data.Sqlite.SqliteTransaction)await openConn.BeginTransactionAsync();

            var id = EricksonLopez.Processes.Abstractions.ProcessId.NewId();
            var corr = EricksonLopez.Processes.Abstractions.CorrelationId.From($"corr-sq-{id.Value:N}");
            var inst = EricksonLopez.Processes.Abstractions.ProcessInstance<SampleOrderState>.Create(
                id,
                EricksonLopez.Processes.Abstractions.ProcessType.From("order.sqlite"),
                EricksonLopez.Processes.Abstractions.ProcessVersion.Initial,
                corr,
                new SampleOrderState("cust-sq", 42m, false),
                DateTimeOffset.UtcNow);

            using (store.BeginTransactionScope(openConn, tx))
            {
                (await store.SaveAsync(inst)).Should().Be(EricksonLopez.Processes.Abstractions.ProcessSaveResult.Success);
            }
            await tx.CommitAsync();

            await using (await store.BeginConnectionScopeAsync())
            {
                await using var nested = await store.BeginConnectionScopeAsync();
                nested.Should().NotBeNull();
                var res = await System.Threading.Tasks.Task.WhenAll(
                    store.GetByIdAsync(id).AsTask(),
                    store.GetByCorrelationIdAsync(corr).AsTask());
                res[0].Should().NotBeNull();
                res[1].Should().NotBeNull();
            }

            recordedSpans.Should().Contain(a =>
                a.OperationName == "db.save" &&
                Equals(a.GetTagItem("db.system"), "sqlite") &&
                Equals(a.GetTagItem("db.collection.name"), "ProcessInstances") &&
                Equals(a.GetTagItem("process.id"), id.Value.ToString()) &&
                Equals(a.GetTagItem("process.revision"), 1L));
            recordedSpans.Should().Contain(a =>
                a.OperationName == "db.get_by_id" &&
                Equals(a.GetTagItem("db.system"), "sqlite") &&
                Equals(a.GetTagItem("db.collection.name"), "ProcessInstances") &&
                Equals(a.GetTagItem("process.id"), id.Value.ToString()));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(tempDb))
            {
                File.Delete(tempDb);
            }
        }
    }
}
