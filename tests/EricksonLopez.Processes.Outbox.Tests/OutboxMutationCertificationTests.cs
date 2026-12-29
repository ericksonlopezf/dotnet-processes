// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Outbox;
using EricksonLopez.Outbox.Persistence;
using EricksonLopez.Processes.Abstractions;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Outbox.Tests;

public sealed class OutboxMutationCertificationTests
{
    private sealed class RejectingSynchronizationContext : SynchronizationContext
    {
        public int PostCallCount;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref PostCallCount);
            ThreadPool.QueueUserWorkItem(static s =>
            {
                var tuple = ((SendOrPostCallback Callback, object? State))s!;
                tuple.Callback(tuple.State);
            }, (d, state));
        }
    }

    private static IEnumerable<ProcessEffect> YieldLazyEffects(params ProcessEffect[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2012:Use ValueTasks correctly", Justification = "NSubstitute callback setup")]
    public async Task DispatchOverloads_GuardClausesEmptyBatchDefaultCorrelationAndBatchTracing_AreVerified()
    {
        var outbox = Substitute.For<IOutbox>();
        var tx = Substitute.For<IOutboxTransactionContext>();
        var dispatcher = new OutboxProcessDispatcher(outbox, TimeProvider.System);
        var processId = ProcessId.NewId();

        // 1. Missing transaction (including empty array!) & null arguments with exact parameter name
        Func<Task> missingTxEmptyEffects = async () => await dispatcher.DispatchEffectsAsync(
            Array.Empty<ProcessEffect>(),
            processId,
            CorrelationId.From("corr-1"),
            CausationId.From("cause-1"),
            transaction: null);
        await missingTxEmptyEffects.Should().ThrowAsync<InvalidOperationException>();

        Func<Task> nullBatchEffects = async () => await dispatcher.DispatchBatchAsync(
            null!,
            processId,
            CorrelationId.From("corr-1"),
            CausationId.From("cause-1"),
            tx);
        await nullBatchEffects.Should().ThrowAsync<ArgumentNullException>().WithParameterName("effects");

        // 2. Empty batch returns immediately without emitting spans or calling StoreAsync
        var recordedSpans = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "EricksonLopez.Processes" && s.Version == "3.0.0",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                if (Equals(a.GetTagItem("process.id"), processId.Value.ToString()))
                {
                    recordedSpans.Add(a);
                }
            }
        };
        ActivitySource.AddActivityListener(listener);

        await dispatcher.DispatchBatchAsync(Array.Empty<ProcessEffect>(), processId, tx);
        recordedSpans.Should().BeEmpty();
        await outbox.DidNotReceiveWithAnyArgs().StoreAsync<object>(default!, default!, default, default, default);

        // 3. default(CorrelationId) fallback to processId on both DispatchEffectAsync and DispatchBatchAsync (lazy IEnumerable)
        var capturedMetadata = new List<OutboxMessageMetadata>();
        outbox.StoreAsync<object>(
                Arg.Any<object>(),
                tx,
                Arg.Do<OutboxMessageMetadata>(m => capturedMetadata.Add(m)),
                Arg.Any<DateTimeOffset?>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => ValueTask.CompletedTask);

        await dispatcher.DispatchEffectAsync(
            new ProcessEffect.Command("single-cmd", "cmd.single"),
            processId,
            default(CorrelationId),
            causationId: null,
            tx);

        await dispatcher.DispatchBatchAsync(
            YieldLazyEffects(
                new ProcessEffect.Command("batch-cmd-1", "cmd.b1"),
                new ProcessEffect.Event("batch-evt-2", "evt.b2")),
            processId,
            default(CorrelationId),
            causationId: null,
            tx);

        capturedMetadata.Should().HaveCount(3);
        capturedMetadata.Should().OnlyContain(m =>
            m.CorrelationId == processId.Value.ToString() &&
            m.CausationId == processId.Value.ToString());

        recordedSpans.Should().Contain(a =>
            a.OperationName == "messaging.dispatch" &&
            Equals(a.GetTagItem("messaging.system"), "outbox") &&
            Equals(a.GetTagItem("messaging.operation"), "publish_batch") &&
            Equals(a.GetTagItem("process.id"), processId.Value.ToString()) &&
            Equals(a.GetTagItem("messaging.batch.message_count"), 2));

        // 4. Pre-canceled CancellationToken in DispatchBatchAsync loop throws OperationCanceledException
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        Func<Task> canceledBatch = async () => await dispatcher.DispatchBatchAsync(
            [new ProcessEffect.Command("c1")],
            processId,
            tx,
            cts.Token);
        await canceledBatch.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2012:Use ValueTasks correctly", Justification = "NSubstitute callback setup")]
    public async Task AllAsyncAwaits_HonorConfigureAwaitFalse_NeverPostingToAmbientSynchronizationContext()
    {
        var outbox = Substitute.For<IOutbox>();
        var tx = Substitute.For<IOutboxTransactionContext>();

        outbox.StoreAsync<object>(
                Arg.Any<object>(),
                tx,
                Arg.Any<OutboxMessageMetadata>(),
                Arg.Any<DateTimeOffset?>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask(Task.Delay(1)));

        var dispatcher = new OutboxProcessDispatcher(outbox, TimeProvider.System);
        var processId = ProcessId.NewId();
        var allVariants = new ProcessEffect[]
        {
            new ProcessEffect.Command("p-cmd", "t.cmd"),
            new ProcessEffect.Event("p-evt", "t.evt"),
            new ProcessEffect.Compensation(new CompensationAction("t.comp", "p-comp")),
            new ProcessEffect.ScheduleTimeout(TimeSpan.FromMinutes(1), "p-to", "t.to")
        };

        var rejectingCtx = new RejectingSynchronizationContext();
        InvalidOperationException? caught = null;
        var dedicatedThread = new Thread(() =>
        {
            var prev = SynchronizationContext.Current;
            try
            {
                foreach (var singleVariant in allVariants)
                {
                    SynchronizationContext.SetSynchronizationContext(rejectingCtx);
                    dispatcher.DispatchEffectAsync(
                        singleVariant,
                        processId,
                        CorrelationId.From("corr-sync"),
                        CausationId.From("cause-sync"),
                        tx).AsTask().GetAwaiter().GetResult();
                }

                SynchronizationContext.SetSynchronizationContext(rejectingCtx);
                dispatcher.DispatchEffectsAsync(
                    allVariants,
                    processId,
                    CorrelationId.From("corr-sync"),
                    CausationId.From("cause-sync"),
                    tx).AsTask().GetAwaiter().GetResult();

                SynchronizationContext.SetSynchronizationContext(rejectingCtx);
                dispatcher.DispatchBatchAsync(
                    allVariants,
                    processId,
                    CorrelationId.From("corr-sync"),
                    CausationId.From("cause-sync"),
                    tx).AsTask().GetAwaiter().GetResult();
            }
            catch (InvalidOperationException ex)
            {
                caught = ex;
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prev);
            }
        })
        {
            IsBackground = true
        };

        dedicatedThread.Start();
        dedicatedThread.Join();

        await Task.CompletedTask;
        caught.Should().BeNull();
        rejectingCtx.PostCallCount.Should().Be(0);
    }
}
