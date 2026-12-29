// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.DependencyInjection;
using EricksonLopez.Processes.Storage.MariaDb;
using EricksonLopez.Processes.Storage.MySql;
using EricksonLopez.Processes.Storage.Oracle;
using EricksonLopez.Processes.Storage.PostgreSql;
using EricksonLopez.Processes.Storage.Sqlite;
using EricksonLopez.Processes.Storage.SqlServer;
using EricksonLopez.Processes.SystemTextJson;
using EricksonLopez.Processes.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Tests;

[Trait("Category", "Unit")]
public sealed class EnterpriseRemediationRegressionTests : IAsyncDisposable
{
    private readonly string _dbPath;
    private readonly string _connectionString;

    public EnterpriseRemediationRegressionTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"rem_reg_{Guid.NewGuid():N}.db");
        _connectionString = $"Data Source={_dbPath}";
    }

    public async ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath))
        {
            try
            {
                File.Delete(_dbPath);
            }
            catch (IOException)
            {
                // Best effort cleanup
            }
        }
        await Task.CompletedTask;
    }

    private async Task InitializeSqliteTableAsync(string tableName = "process_instances")
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync();
#pragma warning disable CA2100
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            CREATE TABLE IF NOT EXISTS {tableName} (
                ProcessId TEXT PRIMARY KEY,
                ProcessType TEXT NOT NULL,
                Version INTEGER NOT NULL,
                Status INTEGER NOT NULL,
                Revision INTEGER NOT NULL,
                CorrelationId TEXT NOT NULL,
                StatePayload TEXT NOT NULL,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                CompletedAt TEXT NULL,
                RecordedCompensations TEXT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync();
#pragma warning restore CA2100
    }

    private static readonly string[] VipPriorityTags = ["vip", "priority"];

    [Fact]
    public void ARCH01_CompensationStepJsonSerializer_RoundTripsComplexNestedPayloads()
    {
        var failedTimestamp = new DateTimeOffset(2026, 11, 6, 12, 5, 0, TimeSpan.Zero);
        var steps = new[]
        {
            new CompensationStep("RefundPayment", new Dictionary<string, object?>
            {
                ["Amount"] = 250.75m,
                ["Currency"] = "USD",
                ["Approved"] = true,
                ["Tags"] = VipPriorityTags
            }, new DateTimeOffset(2026, 11, 6, 12, 0, 0, TimeSpan.Zero)),
            new CompensationStep("ReleaseInventory", "SKU-999", new DateTimeOffset(2026, 11, 6, 12, 1, 0, TimeSpan.Zero))
                .WithFailure("Gateway timeout", failedTimestamp),
            new CompensationStep("NotifyAudit", string.Empty, new DateTimeOffset(2026, 11, 6, 12, 2, 0, TimeSpan.Zero))
        };

        var json = CompensationStepJsonSerializer.Serialize(steps);
        json.Should().NotBeNullOrWhiteSpace();

        var restored = CompensationStepJsonSerializer.Deserialize(json);
        restored.Should().HaveCount(3);
        restored[0].StepName.Should().Be("RefundPayment");
        restored[0].HasFailed.Should().BeFalse();
        var dict = restored[0].Payload.Should().BeAssignableTo<IReadOnlyDictionary<string, object?>>().Subject;
        dict["Amount"].Should().Be(250.75m);
        dict["Currency"].Should().Be("USD");
        dict["Approved"].Should().Be(true);
        var tags = dict["Tags"].Should().BeAssignableTo<IReadOnlyList<object?>>().Subject;
        tags.Should().Equal("vip", "priority");

        restored[1].StepName.Should().Be("ReleaseInventory");
        restored[1].Payload.Should().Be("SKU-999");
        restored[1].HasFailed.Should().BeTrue();
        restored[1].FailureReason.Should().Be("Gateway timeout");
        restored[1].FailedAt.Should().Be(failedTimestamp);

        restored[2].StepName.Should().Be("NotifyAudit");
        restored[2].Payload.Should().Be(string.Empty);
    }

    [Fact]
    public async Task CONC01_SqliteProcessStore_ConcurrentInitialRevision1Inserts_ReturnsSingleSuccessAndConcurrencyConflictForLosers()
    {
        await InitializeSqliteTableAsync();
        var serializer = new SystemTextJsonProcessStateSerializer<AuditState>(AuditJsonContext.Default.AuditState);
        var store = new SqliteProcessStore<AuditState>(_connectionString, serializer, "process_instances");

        var sharedProcessId = ProcessId.NewId();
        const int concurrentWriters = 16;
        using var barrier = new Barrier(concurrentWriters);

        var tasks = Enumerable.Range(0, concurrentWriters).Select(i => Task.Run(async () =>
        {
            var instance = ProcessInstance<AuditState>.Create(
                sharedProcessId,
                ProcessType.From("ConcurrentInitSaga"),
                ProcessVersion.Initial,
                CorrelationId.From($"corr-{i}"),
                new AuditState($"writer-{i}", i),
                DateTimeOffset.UtcNow);

            barrier.SignalAndWait(TimeSpan.FromSeconds(5));
            return await store.SaveAsync(instance);
        })).ToArray();

        var results = await Task.WhenAll(tasks);

        results.Count(r => r == ProcessSaveResult.Success).Should().Be(1,
            "Exactly one concurrent Revision 1 insert must win");
        results.Count(r => r == ProcessSaveResult.ConcurrencyConflict).Should().Be(concurrentWriters - 1,
            "All losing concurrent Revision 1 inserts must return ConcurrencyConflict without throwing unhandled DB exceptions");
    }

    [Fact]
    public void CONC02_PERF04_DefaultBackoffStrategy_EnforcesExponentialGrowthJitterAndCeiling()
    {
        // Attempt 0: 50 * 2^0 + [0..49] = [50..99] ms
        ProcessCoordinator<AuditState>.DefaultBackoffStrategy(0).TotalMilliseconds.Should().BeInRange(50, 99);

        // Attempt 1: 50 * 2^1 + [0..49] = [100..149] ms
        var attempt1Samples = Enumerable.Range(0, 40)
            .Select(_ => ProcessCoordinator<AuditState>.DefaultBackoffStrategy(1).TotalMilliseconds)
            .ToList();
        attempt1Samples.Should().AllSatisfy(ms => ms.Should().BeInRange(100, 149));
        attempt1Samples.Distinct().Count().Should().BeGreaterThan(5);

        // Attempt 20 (capped at maxDelay=1000 + [0..49] = [1000..1049] ms, never overflows)
        var attempt20 = ProcessCoordinator<AuditState>.DefaultBackoffStrategy(20).TotalMilliseconds;
        attempt20.Should().BeInRange(1_000, 1_049);
    }

    [Fact]
    public async Task PERF05_SqliteProcessStore_BeginConnectionScopeAsync_LeasesAndReusesConnectionAcrossOperations()
    {
        await InitializeSqliteTableAsync();
        var serializer = new SystemTextJsonProcessStateSerializer<AuditState>(AuditJsonContext.Default.AuditState);
        var store = new SqliteProcessStore<AuditState>(_connectionString, serializer, "process_instances");
        var id = ProcessId.NewId();

        await using (var scope = await ((IProcessStore<AuditState>)store).BeginConnectionScopeAsync())
        {
            scope.Should().NotBeNull();

            var instance = ProcessInstance<AuditState>.Create(
                id,
                ProcessType.From("LeaseSaga"),
                ProcessVersion.Initial,
                CorrelationId.From("lease-1"),
                new AuditState("v1", 1),
                DateTimeOffset.UtcNow);

            (await store.SaveAsync(instance)).Should().Be(ProcessSaveResult.Success);
            var loaded = await store.GetByIdAsync(id);
            loaded.Should().NotBeNull();

            var advanced = loaded!.Advance(new AuditState("v2", 2), ProcessStatus.Completed, DateTimeOffset.UtcNow);
            (await store.SaveAsync(advanced)).Should().Be(ProcessSaveResult.Success);
            store.ConnectionOpenCount.Should().Be(1, "All operations inside BeginConnectionScopeAsync must reuse the single leased physical connection");
        }

        // Verify data remains accessible after scope disposal
        var finalState = await store.GetByIdAsync(id);
        finalState.Should().NotBeNull();
        finalState!.Status.Should().Be(ProcessStatus.Completed);
        finalState.Revision.Value.Should().Be(2);
    }

    [Fact]
    public async Task SEC04_SqliteProcessStore_QuotesSchemaQualifiedTableNameInQueries()
    {
        await InitializeSqliteTableAsync("process_instances");
        var serializer = new SystemTextJsonProcessStateSerializer<AuditState>(AuditJsonContext.Default.AuditState);
        var store = new SqliteProcessStore<AuditState>(_connectionString, serializer, "main.process_instances");

        var id = ProcessId.NewId();
        var instance = ProcessInstance<AuditState>.Create(
            id,
            ProcessType.From("SchemaQualifiedSaga"),
            ProcessVersion.Initial,
            CorrelationId.From("schema-1"),
            new AuditState("ok", 1),
            DateTimeOffset.UtcNow);

        (await store.SaveAsync(instance)).Should().Be(ProcessSaveResult.Success);
        var loaded = await store.GetByIdAsync(id);
        loaded.Should().NotBeNull();
        loaded!.State.Value.Should().Be("ok");
    }

    [Theory]
    [InlineData("Data Source=../../../etc/passwd")]
    [InlineData("Data Source=..\\..\\Windows\\System32\\config\\SAM")]
    public void SEC05_SqliteStorageOptions_RejectsPathTraversalOutsideAllowedRoot(string maliciousConnectionString)
    {
        var serializer = new SystemTextJsonProcessStateSerializer<AuditState>(AuditJsonContext.Default.AuditState);
        var act = () => new SqliteProcessStore<AuditState>(maliciousConnectionString, serializer);
        act.Should().Throw<UnauthorizedAccessException>();
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=file:memdb1?mode=memory&cache=shared")]
    public void SEC05_SqliteStorageOptions_AllowsInMemoryConnectionStrings(string memoryConnectionString)
    {
        var serializer = new SystemTextJsonProcessStateSerializer<AuditState>(AuditJsonContext.Default.AuditState);
        var act = () => new SqliteProcessStore<AuditState>(memoryConnectionString, serializer);
        act.Should().NotThrow();
    }

    [Fact]
    public void SEC01_ProcessDiagnostics_ScrubsSensitiveCredentialsAndClassifiesFailureReasons()
    {
        var raw = "SqlException: Login failed for user 'admin'; Password=MyTopSecretPassword!; ApiKey=sk-live-987654321; Token=eyJhbGciOi";
        var scrubbed = ProcessDiagnostics.ScrubSensitiveData(raw);

        scrubbed.Should().NotContain("MyTopSecretPassword!");
        scrubbed.Should().NotContain("sk-live-987654321");
        scrubbed.Should().NotContain("eyJhbGciOi");
        scrubbed.Should().Contain("Password=[REDACTED]");
        scrubbed.Should().Contain("ApiKey=[REDACTED]");
        scrubbed.Should().Contain("Token=[REDACTED]");

        ProcessDiagnostics.ClassifyFailureReason("Operation timed out after 30s").Should().Be(ProcessFailureCategory.Timeout);
        ProcessDiagnostics.ClassifyFailureReason("SQL connection reset").Should().Be(ProcessFailureCategory.Database);
        ProcessDiagnostics.ClassifyFailureReason("Optimistic concurrency conflict").Should().Be(ProcessFailureCategory.ConcurrencyConflict);
        ProcessDiagnostics.ClassifyFailureReason("Compensation step failed").Should().Be(ProcessFailureCategory.CompensationFailure);
        ProcessDiagnostics.ClassifyFailureReason("Invalid order amount").Should().Be(ProcessFailureCategory.ValidationFailure);
        ProcessDiagnostics.ClassifyFailureReason("Network unavailable").Should().Be(ProcessFailureCategory.TransientFault);
        ProcessDiagnostics.ClassifyFailureReason("Insufficient inventory").Should().Be(ProcessFailureCategory.BusinessRuleViolation);
        ProcessDiagnostics.ClassifyFailureReason(null).Should().Be(ProcessFailureCategory.Unknown);
    }

    [Fact]
    public void SEC03_PERF07_SystemTextJsonSerializer_Enforces64KbDefaultLimitAgainstOversizedPayloads()
    {
        var serializer = new SystemTextJsonProcessStateSerializer<AuditState>(AuditJsonContext.Default.AuditState);
        serializer.MaxPayloadSizeBytes.Should().Be(65_536);

        var oversizedBomb = new byte[70_000];
        Array.Fill(oversizedBomb, (byte)' ');

        var act = () => serializer.Deserialize(oversizedBomb);
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*exceeds the configured maximum allowed size of 65536 bytes*");
    }

    [Fact]
    public void API01_ProcessExecutionResult_DistinguishesBusinessFailureFromSuccessAndPersisted()
    {
        var initial = ProcessInstance<AuditState>.Create(
            ProcessId.NewId(),
            ProcessType.From("order.saga"),
            ProcessVersion.Initial,
            CorrelationId.NewId(),
            new AuditState("init", 0),
            DateTimeOffset.UtcNow);

        var failedInstance = initial.Advance(
            new AuditState("failed", 1),
            ProcessStatus.Failed,
            DateTimeOffset.UtcNow);

        var businessFailureResult = new ProcessExecutionResult<AuditState>(
            failedInstance,
            Array.Empty<ProcessEffect>(),
            ProcessSaveResult.Success,
            failureReason: "Payment declined");

        businessFailureResult.IsPersisted.Should().BeTrue();
        businessFailureResult.IsBusinessFailure.Should().BeTrue();
        businessFailureResult.IsSuccess.Should().BeFalse("Persisted Failed status must not report IsSuccess = true");
        businessFailureResult.FailureReason.Should().Be("Payment declined");
    }

    public sealed record WorkflowEvent(Guid Id, string StepName);

    public sealed class WorkflowCorrelation : IProcessCorrelation<WorkflowEvent>
    {
        public ProcessId ExtractProcessId(WorkflowEvent @event) => ProcessId.From(@event.Id);
        public CorrelationId ExtractCorrelationId(WorkflowEvent @event) => CorrelationId.From(@event.Id.ToString());
    }

    public sealed class WorkflowHandler : IProcessHandler<AuditState, WorkflowEvent>
    {
        public ProcessType Type => ProcessType.From("WorkflowProcess");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<AuditState>> HandleAsync(
            AuditState state,
            WorkflowEvent @event,
            ProcessContext context)
        {
            var nextStep = state.Step + 1;
            var nextStatus = nextStep >= 2 ? ProcessStatus.Completed : ProcessStatus.Running;
            return ValueTask.FromResult(ProcessTransitionResult<AuditState>.Advance(
                state with { Value = @event.StepName, Step = nextStep },
                nextStatus));
        }
    }

    [Fact]
    public async Task API03_API05_IProcessCoordinator_ResolvesFromDi_AndExecutesStartAsyncAndResumeAsync()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IProcessStore<AuditState>>(new InMemoryProcessStore<AuditState>());
        services.AddProcessCoordinator<AuditState>();

        using var provider = services.BuildServiceProvider();
        var coordinator = provider.GetRequiredService<IProcessCoordinator<AuditState>>();
        coordinator.Should().NotBeNull();

        var handler = new WorkflowHandler();
        var correlation = new WorkflowCorrelation();
        var workflowId = Guid.NewGuid();

        // ResumeAsync on non-existent process throws ProcessNotFoundException
        var actResumeMissing = async () => await coordinator.ResumeAsync(
            handler,
            correlation,
            new WorkflowEvent(workflowId, "Missing"));
        await actResumeMissing.Should().ThrowAsync<ProcessNotFoundException>();

        // StartAsync initiates the process
        var startResult = await coordinator.StartAsync(
            handler,
            correlation,
            new WorkflowEvent(workflowId, "Step1"),
            static _ => new AuditState("Initial", 0));

        startResult.IsSuccess.Should().BeTrue();
        startResult.Instance.Status.Should().Be(ProcessStatus.Running);
        startResult.Instance.State.Step.Should().Be(1);

        // Calling StartAsync with a null initialStateFactory throws ArgumentNullException
        var actNullFactory = async () => await coordinator.StartAsync(
            handler,
            correlation,
            new WorkflowEvent(workflowId, "NullFactory"),
            initialStateFactory: null!);
        await actNullFactory.Should().ThrowAsync<ArgumentNullException>();

        // ResumeAsync continues the existing process to completion
        var resumeResult = await coordinator.ResumeAsync(
            handler,
            correlation,
            new WorkflowEvent(workflowId, "Step2"));

        resumeResult.IsSuccess.Should().BeTrue();
        resumeResult.Instance.Status.Should().Be(ProcessStatus.Completed);
        resumeResult.Instance.State.Step.Should().Be(2);
    }

    [Fact]
    public void API04_ProcessDefinitionBuilder_ValidateGraph_AcceptsValidGraphAndRejectsDeadEndStates()
    {
        var validDefinition = new ProcessDefinitionBuilder<AuditState>(
                ProcessType.From("valid.order"),
                ProcessVersion.Initial)
            .AddTransition(ProcessStatus.Initialized, ProcessStatus.Running, "OrderStarted")
            .AddTransition(ProcessStatus.Running, ProcessStatus.Suspended, "AwaitPayment")
            .AddTransition(ProcessStatus.Suspended, ProcessStatus.Completed, "PaymentReceived")
            .AddTransition(ProcessStatus.Suspended, ProcessStatus.Compensating, "PaymentFailed")
            .AddTransition(ProcessStatus.Compensating, ProcessStatus.Compensated, "RefundCompleted")
            .Build();

        validDefinition.Transitions.Should().HaveCount(5);

        // Dead-end graph: Suspended has no path to any terminal status
        var deadEndBuilder = new ProcessDefinitionBuilder<AuditState>(
                ProcessType.From("deadend.order"),
                ProcessVersion.Initial)
            .AddTransition(ProcessStatus.Initialized, ProcessStatus.Running, "Start")
            .AddTransition(ProcessStatus.Running, ProcessStatus.Completed, "FastTrack")
            .AddTransition(ProcessStatus.Running, ProcessStatus.Suspended, "SuspendForever");

        var actDeadEnd = () => deadEndBuilder.Build();
        actDeadEnd.Should().Throw<InvalidOperationException>()
            .WithMessage("*dead-end*Suspended*");

        // Invalid transition Running -> Initialized
        var runningInstance = ProcessInstance<AuditState>.Create(
                ProcessId.NewId(),
                ProcessType.From("guard.test"),
                ProcessVersion.Initial,
                CorrelationId.NewId(),
                new AuditState("init", 0),
                DateTimeOffset.UtcNow)
            .Advance(new AuditState("running", 1), ProcessStatus.Running, DateTimeOffset.UtcNow);

        var actInvalidAdvance = () => runningInstance.Advance(
            new AuditState("invalid", 2),
            ProcessStatus.Initialized,
            DateTimeOffset.UtcNow);
        actInvalidAdvance.Should().Throw<InvalidProcessTransitionException>()
            .WithMessage("*Cannot transition process*from 'Running' to 'Initialized'*");
    }

    [Fact]
    public void COMPAT01_ProcessContext_UsesFrozenDictionaryEmptySingletonWhenItemsNullOrEmpty()
    {
        var ctx = ProcessContext.Create(ProcessId.NewId(), CorrelationId.NewId());
        ReferenceEquals(ctx.Items, FrozenDictionary<string, object?>.Empty).Should().BeTrue();
    }

    [Fact]
    public void COMPAT04_DomainIdentifiers_ParseUtf8SpansAndPoolRepeatedProcessTypeStrings()
    {
        var expectedGuid = Guid.NewGuid();
        var guidUtf8 = Encoding.UTF8.GetBytes(expectedGuid.ToString("D"));

        ProcessId.TryParse(guidUtf8, null, out var parsedPid).Should().BeTrue();
        parsedPid.Value.Should().Be(expectedGuid);

        ProcessVersion.TryParse("42"u8, null, out var parsedVersion).Should().BeTrue();
        parsedVersion.Value.Should().Be(42);

        Revision.TryParse("99"u8, null, out var parsedRevision).Should().BeTrue();
        parsedRevision.Value.Should().Be(99);

        CorrelationId.TryParse("corr-utf8-1"u8, null, out var parsedCorr).Should().BeTrue();
        parsedCorr.Value.Should().Be("corr-utf8-1");

        CausationId.TryParse("caus-utf8-1"u8, null, out var parsedCaus).Should().BeTrue();
        parsedCaus.Value.Should().Be("caus-utf8-1");

        MessageId.TryParse("msg-utf8-1"u8, null, out var parsedMsg).Should().BeTrue();
        parsedMsg.Value.Should().Be("msg-utf8-1");

        var typeUtf8 = "order.fulfillment.v1"u8;
        var pt1 = ProcessType.Parse(typeUtf8, null);
        var pt2 = ProcessType.Parse(typeUtf8, null);
        ReferenceEquals(pt1.Value, pt2.Value).Should().BeTrue("ProcessType UTF-8 parser must pool repeated short type names");
    }

    [Fact]
    public async Task COMPAT05_SqliteProcessStore_EmitsOpenTelemetryDatabaseClientChildSpans()
    {
        await InitializeSqliteTableAsync();
        var capturedActivities = new List<Activity>();

        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ProcessDiagnostics.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => capturedActivities.Add(activity)
        };
        ActivitySource.AddActivityListener(listener);

        var serializer = new SystemTextJsonProcessStateSerializer<AuditState>(AuditJsonContext.Default.AuditState);
        var store = new SqliteProcessStore<AuditState>(_connectionString, serializer, "process_instances");
        var pid = ProcessId.NewId();
        var instance = ProcessInstance<AuditState>.Create(
            pid,
            ProcessType.From("TraceSaga"),
            ProcessVersion.Initial,
            CorrelationId.NewId(),
            new AuditState("s1", 1),
            DateTimeOffset.UtcNow);

        await store.SaveAsync(instance);
        await store.GetByIdAsync(pid);

        capturedActivities.Should().Contain(a => a.OperationName == "db.save" && a.Kind == ActivityKind.Client);
        capturedActivities.Should().Contain(a => a.OperationName == "db.get_by_id" && a.Kind == ActivityKind.Client);
    }

    [Fact]
    public void COMPAT06_SqlServerStorageOptions_ValidatesCrossPlatformTlsConfiguration()
    {
        var strictTlsConnectionString = "Server=tcp:sql.example.com,1433;Database=Processes;User Id=app;Password=Pass123!;Encrypt=True;TrustServerCertificate=False;";
        SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration(
            strictTlsConnectionString,
            logger: null,
            simulateNonWindows: true).Should().BeTrue();

        var trustedCertConnectionString = "Server=tcp:sql.example.com,1433;Database=Processes;User Id=app;Password=Pass123!;Encrypt=True;TrustServerCertificate=True;";
        SqlServerStorageOptions.ValidateCrossPlatformTlsConfiguration(
            trustedCertConnectionString,
            logger: null,
            simulateNonWindows: true).Should().BeFalse();
    }

    [Fact]
    public void SEC05_SqliteStorageSecurityValidator_BlocksFileUriTraversalAndResolvesRelativePathAgainstAllowedRoot()
    {
        var allowedRoot = Path.Combine(Path.GetTempPath(), $"sqlite_root_{Guid.NewGuid():N}");

        // 1. file: URI traversal must be blocked, not bypassed
        var fileUriTraversal = () => SqliteStorageSecurityValidator.SanitizeAndValidatePath(
            "Data Source=file:../../../etc/passwd",
            allowedRoot);
        fileUriTraversal.Should().Throw<UnauthorizedAccessException>();

        // 2. Relative filename must resolve inside allowedRootDirectory
        var sanitized = SqliteStorageSecurityValidator.SanitizeAndValidatePath(
            "Data Source=nested/app.db",
            allowedRoot);
        sanitized.Should().Contain(Path.Combine(Path.GetFullPath(allowedRoot), "nested", "app.db"));

        // 3. In-memory file::memory: URI must still be permitted
        SqliteStorageSecurityValidator.SanitizeAndValidatePath(
            "Data Source=file::memory:?cache=shared",
            allowedRoot).Should().Contain("file::memory:");
    }

    [Fact]
    public async Task PERF05_And_SEC01_ProcessCoordinator_CompensateAsync_LeasesSingleConnectionAndScrubsSensitiveFailureReason()
    {
        await InitializeSqliteTableAsync();
        var capturedActivities = new List<Activity>();

        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ProcessDiagnostics.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => capturedActivities.Add(activity)
        };
        ActivitySource.AddActivityListener(listener);

        var serializer = new SystemTextJsonProcessStateSerializer<AuditState>(AuditJsonContext.Default.AuditState);
        var store = new SqliteProcessStore<AuditState>(_connectionString, serializer, "process_instances");
        var coordinator = new ProcessCoordinator<AuditState>(store);

        var pid = ProcessId.NewId();
        var now = DateTimeOffset.UtcNow;
        var instance = new ProcessInstance<AuditState>(
            id: pid,
            type: ProcessType.From("FailingCompSaga"),
            version: ProcessVersion.Initial,
            status: ProcessStatus.Running,
            revision: Revision.Initial,
            correlationId: CorrelationId.NewId(),
            createdAt: now,
            updatedAt: now,
            completedAt: null,
            state: new AuditState("running", 1),
            recordedCompensations: [new CompensationStep("Step1", "payload-1", now)]);

        await store.SaveAsync(instance);
        var openCountBeforeCompensate = store.ConnectionOpenCount;

        var failingSaga = new SecretLeakingCompensationSaga();
        var result = await coordinator.CompensateAsync(pid, failingSaga);

        // PERF-05: 3-parameter CompensateAsync must open only 1 connection across pre-read + compensation loop
        (store.ConnectionOpenCount - openCountBeforeCompensate).Should().Be(1);
        result.Instance.Status.Should().Be(ProcessStatus.Failed);

        // CompensationStepFailed ActivityEvent must scrub credentials
        var compActivity = capturedActivities.FirstOrDefault(a => a.OperationName == "Process FailingCompSaga.Compensate");
        compActivity.Should().NotBeNull();
        var failEvt = compActivity!.Events.First(e => e.Name == "CompensationStepFailed");
        var errorReasonTag = failEvt.Tags.First(t => t.Key == "error.reason").Value?.ToString();
        errorReasonTag.Should().NotContain("SuperSecretCompPass!");
        errorReasonTag.Should().Contain("[REDACTED]");
    }

    private sealed class SecretLeakingCompensationSaga : IProcess<AuditState>, ICompensationHandler<AuditState>
    {
        public ProcessType Type => ProcessType.From("FailingCompSaga");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<AuditState>> CompensateAsync(
            AuditState state,
            CompensationAction action,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<AuditState>.Fail(
                state,
                "DB error with Password=SuperSecretCompPass!; during compensation"));
    }

    [Fact]
    public void COMPAT04_StringBackedIdentifiers_RejectInvalidUtf8Bytes()
    {
        ReadOnlySpan<byte> invalidUtf8 = [0xFF, 0xFE, 0xC3, 0x28];

        ProcessType.TryParse(invalidUtf8, null, out _).Should().BeFalse();
        CorrelationId.TryParse(invalidUtf8, null, out _).Should().BeFalse();
        CausationId.TryParse(invalidUtf8, null, out _).Should().BeFalse();
        MessageId.TryParse(invalidUtf8, null, out _).Should().BeFalse();
    }
}
