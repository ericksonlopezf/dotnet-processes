// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;

namespace EricksonLopez.Processes.Showcase.Levels;

public sealed class Level07_ScalabilityAndPerformance : ILevel
{
    public int LevelNumber => 7;
    public string Title => "High-Throughput, Zero-Allocation & Observability";

    public async Task RunAsync()
    {
        Console.WriteLine("=== LEVEL 07: HIGH-THROUGHPUT, ZERO-ALLOCATION & OBSERVABILITY ===");

        // 1. Sustained sequential transitions
        var store = new InMemoryProcessStore<FastCounterState>();
        var coordinator = new ProcessCoordinator<FastCounterState>(store);
        var process = new FastThroughputProcess();
        var correlation = new FastStepCorrelation();

        const int iterations = 2000;
        var processId = Guid.NewGuid();
        await coordinator.ExecuteAsync(process, correlation, new FastStepEvent(processId, 1), _ => new FastCounterState(0), canInitiate: true);

        var sw = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            await coordinator.ExecuteAsync(process, correlation, new FastStepEvent(processId, 1));
        }
        sw.Stop();
        var opsPerSec = iterations / Math.Max(0.0001, sw.Elapsed.TotalSeconds);
        Console.WriteLine($"  Throughput: {iterations:N0} transitions in {sw.ElapsedMilliseconds}ms ({opsPerSec:N0} ops/s)");

        // 2. Zero-allocation UTF-8 & Span identifier parsing/formatting
        ReadOnlySpan<byte> utf8Type = "order.fulfillment"u8;
        _ = ProcessType.TryParse(utf8Type, null, out var parsedType);
        _ = ProcessVersion.TryParse("3"u8, null, out var parsedVersion);
        _ = Revision.TryParse("42"u8, null, out var parsedRevision);
        Span<char> stackOut = stackalloc char[64];
        _ = parsedType.TryFormat(stackOut, out var charsWritten, default, null);
        Console.WriteLine($"  UTF-8 Zero-Alloc Parse -> Type='{parsedType}', Version={parsedVersion.Value}, Revision={parsedRevision.Value}, FormattedChars={charsWritten}");

        // 3. ProcessDiagnostics & OpenTelemetry integration
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ProcessDiagnostics.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);

        var diagResult = await coordinator.ExecuteAsync(
            process,
            correlation,
            new FastStepEvent(Guid.NewGuid(), 5),
            _ => new FastCounterState(0),
            canInitiate: true);

        ProcessDiagnostics.RecordProcessStarted(process.Type.Value, process.Version.Value);
        ProcessDiagnostics.RecordProcessCompleted(process.Type.Value, process.Version.Value);
        ProcessDiagnostics.RecordProcessFailed(process.Type.Value, process.Version.Value, "Database connection timeout");
        ProcessDiagnostics.RecordProcessFailed(process.Type.Value, process.Version.Value, ProcessFailureCategory.Timeout);
        ProcessDiagnostics.RecordProcessCompensated(process.Type.Value, process.Version.Value);
        ProcessDiagnostics.RecordConcurrencyConflict(process.Type.Value, process.Version.Value);
        ProcessDiagnostics.RecordTransitionDuration(process.Type.Value, 1.25);

        var category = ProcessDiagnostics.ClassifyFailureReason("Transient network unavailable");
        var scrubbed = ProcessDiagnostics.ScrubSensitiveData("Connection failed: password=DemoPassword123;token=eyJ0eXAi");
        Console.WriteLine($"  Diagnostics ({ProcessDiagnostics.InstrumentationVersion}) -> Status={diagResult.Instance.Status}, Category={category}, Scrubbed='{scrubbed}'");
    }

    public sealed record FastCounterState(int Value) : IProcessState;
    public sealed record FastStepEvent(Guid Id, int Increment);

    public sealed class FastThroughputProcess :
        IProcess<FastCounterState>,
        IProcessHandler<FastCounterState, FastStepEvent>
    {
        public ProcessType Type => ProcessType.From("fast.throughput.process");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<FastCounterState>> HandleAsync(
            FastCounterState state,
            FastStepEvent eventMessage,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<FastCounterState>.Advance(
                state with { Value = state.Value + eventMessage.Increment }));
    }

    public sealed class FastStepCorrelation : IProcessCorrelation<FastStepEvent>
    {
        public ProcessId ExtractProcessId(FastStepEvent @event) => ProcessId.From(@event.Id);
        public CorrelationId ExtractCorrelationId(FastStepEvent @event) => CorrelationId.From(@event.Id.ToString());
    }
}
