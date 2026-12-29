// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;

namespace EricksonLopez.Processes.Benchmarks;

[MemoryDiagnoser]
public class ExtendedProcessBenchmarks
{
    private BenchmarkProcessStore _store = null!;
    private ProcessCoordinator<BenchmarkOrderState> _coordinator = null!;
    private BenchmarkOrderHandler _handler = null!;
    private BenchmarkOrderCreatedCorrelation _correlation = null!;
    private Guid _orderId;
    private BenchmarkOrderCreated _event = null!;
    private ContendedBenchmarkStore _contendedStore = null!;
    private ProcessCoordinator<BenchmarkOrderState> _contendedCoordinator = null!;

    [GlobalSetup]
    public void Setup()
    {
        _store = new BenchmarkProcessStore();
        _coordinator = new ProcessCoordinator<BenchmarkOrderState>(
            _store,
            options: new ProcessCoordinatorOptions { MaxConcurrencyRetries = 3 });
        _handler = new BenchmarkOrderHandler();
        _correlation = new BenchmarkOrderCreatedCorrelation();
        _orderId = Guid.NewGuid();
        _event = new BenchmarkOrderCreated(_orderId, 199.99m);

        var initialInstance = ProcessInstance<BenchmarkOrderState>.Create(
            ProcessId.From(_orderId),
            _handler.Type,
            _handler.Version,
            CorrelationId.From(_orderId.ToString()),
            new BenchmarkOrderState(_orderId.ToString(), 199.99m, true),
            DateTimeOffset.UtcNow);

        _store.SaveAsync(initialInstance).AsTask().GetAwaiter().GetResult();

        _contendedStore = new ContendedBenchmarkStore(initialInstance);
        _contendedCoordinator = new ProcessCoordinator<BenchmarkOrderState>(
            _contendedStore,
            options: new ProcessCoordinatorOptions { MaxConcurrencyRetries = 5 },
            backoffStrategy: static _ => TimeSpan.Zero);
    }

    [Benchmark]
    public async ValueTask<ProcessExecutionResult<BenchmarkOrderState>> LongRunningProcess()
    {
        var workflowOrderId = Guid.NewGuid();
        var evt = new BenchmarkOrderCreated(workflowOrderId, 100.00m);

        await _coordinator.StartAsync(
            _handler,
            _correlation,
            evt,
            static e => new BenchmarkOrderState(e.OrderId.ToString(), e.Amount, false));

        await _coordinator.ResumeAsync(_handler, _correlation, evt with { Amount = 150.00m });
        return await _coordinator.ResumeAsync(_handler, _correlation, evt with { Amount = 200.00m });
    }

    [Benchmark]
    public async ValueTask<int> BulkEventThroughput()
    {
        var completed = 0;
        for (var i = 0; i < 32; i++)
        {
            var res = await _coordinator.ExecuteAsync(_handler, _correlation, _event, canInitiate: false);
            if (res.IsSuccess)
            {
                completed++;
            }
        }

        return completed;
    }

    [Benchmark]
    public async ValueTask<ProcessExecutionResult<BenchmarkOrderState>> ConcurrentOptimisticConcurrencyRetries()
    {
        _contendedStore.ResetContention(conflictsBeforeSuccess: 2);
        return await _contendedCoordinator.ExecuteAsync(_handler, _correlation, _event, canInitiate: false);
    }

    [Benchmark]
    public async ValueTask<bool> CancellationLatency()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        try
        {
            await _coordinator.ExecuteAsync(_handler, _correlation, _event, canInitiate: false, cancellationToken: cts.Token);
            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }

    [Benchmark]
    public async ValueTask<Revision> MemorySoakStability()
    {
        ProcessExecutionResult<BenchmarkOrderState> last = default!;
        for (var i = 0; i < 64; i++)
        {
            last = await _coordinator.ExecuteAsync(_handler, _correlation, _event, canInitiate: false);
        }

        return last.Instance.Revision;
    }

    private sealed class ContendedBenchmarkStore : IProcessStore<BenchmarkOrderState>
    {
        private readonly ProcessInstance<BenchmarkOrderState> _seed;
        private int _remainingConflicts;

        public ContendedBenchmarkStore(ProcessInstance<BenchmarkOrderState> seed)
        {
            _seed = seed;
        }

        public void ResetContention(int conflictsBeforeSuccess) =>
            Interlocked.Exchange(ref _remainingConflicts, conflictsBeforeSuccess);

        public ValueTask<ProcessInstance<BenchmarkOrderState>?> GetByIdAsync(ProcessId id, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<ProcessInstance<BenchmarkOrderState>?>(_seed);

        public ValueTask<ProcessSaveResult> SaveAsync(ProcessInstance<BenchmarkOrderState> instance, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Decrement(ref _remainingConflicts) >= 0)
            {
                return ValueTask.FromResult(ProcessSaveResult.ConcurrencyConflict);
            }

            return ValueTask.FromResult(ProcessSaveResult.Success);
        }

        public ValueTask<bool> ExistsAsync(ProcessId id, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(true);
    }
}
