// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;
using Xunit;

namespace EricksonLopez.Processes.Tests.Execution;

[Trait("Category", "Unit")]
public sealed class ProcessCoordinatorTerminalCompensationTests
{
    private sealed record TestState(string Data, int Step) : IProcessState;

    private sealed class DummySagaHandler : ISaga<TestState>, ICompensationHandler<TestState>
    {
        public ProcessType Type => ProcessType.From("test.saga");
        public ProcessVersion Version => ProcessVersion.Initial;
        public List<string> ExecutedCompensations { get; } = new();

        public ValueTask<ProcessTransitionResult<TestState>> CompensateAsync(
            TestState currentState,
            CompensationAction action,
            ProcessContext context)
        {
            ExecutedCompensations.Add(action.StepName);
            return ValueTask.FromResult(ProcessTransitionResult<TestState>.Advance(
                currentState with { Step = currentState.Step - 1 },
                ProcessStatus.Compensating));
        }
    }

    [Fact]
    public async Task CompensateAsync_WhenInstanceIsCompleted_ReturnsSuccessIdempotentlyWithoutAdvancingOrThrowing()
    {
        // Arrange: Prepare an instance in Completed status with a recorded compensation step
        var store = new InMemoryProcessStore<TestState>();
        var coordinator = new ProcessCoordinator<TestState>(store);
        var processId = ProcessId.NewId();
        var handler = new DummySagaHandler();
        var now = DateTimeOffset.UtcNow;

        var step = new CompensationStep("StepA_Rollback", new { Amount = 100 }, now);
        var created = ProcessInstance<TestState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-123"),
            new TestState("Done", 10),
            now);
        await store.SaveAsync(created);
        var completedInstance = created.Advance(
            new TestState("Done", 10),
            ProcessStatus.Completed,
            now,
            newCompensations: new[] { step });

        var saveResult = await store.SaveAsync(completedInstance);
        saveResult.Should().Be(ProcessSaveResult.Success);

        // Act: CompensateAsync on Completed instance (ARCH-02)
        var result = await coordinator.CompensateAsync(processId, handler);

        // Assert: Idempotent success returned without crashing
        result.Should().NotBeNull();
        result.SaveResult.Should().Be(ProcessSaveResult.Success);
        result.Instance.Status.Should().Be(ProcessStatus.Completed);
        result.Instance.RecordedCompensations.Should().HaveCount(1, "Recorded compensations should not be modified on terminal Completed instance");
        handler.ExecutedCompensations.Should().BeEmpty("Compensation steps must not execute for already completed processes");
    }

    [Fact]
    public async Task CompensateAsync_WhenInstanceIsAlreadyCompensated_ReturnsSuccessIdempotently()
    {
        var store = new InMemoryProcessStore<TestState>();
        var coordinator = new ProcessCoordinator<TestState>(store);
        var processId = ProcessId.NewId();
        var handler = new DummySagaHandler();
        var now = DateTimeOffset.UtcNow;

        var created = ProcessInstance<TestState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-456"),
            new TestState("Compensated", 0),
            now);
        await store.SaveAsync(created);
        var compensatedInstance = created.Advance(
            new TestState("Compensated", 0),
            ProcessStatus.Compensated,
            now);

        await store.SaveAsync(compensatedInstance);

        // Act
        var result = await coordinator.CompensateAsync(processId, handler);

        // Assert
        result.Should().NotBeNull();
        result.SaveResult.Should().Be(ProcessSaveResult.Success);
        result.Instance.Status.Should().Be(ProcessStatus.Compensated);
        handler.ExecutedCompensations.Should().BeEmpty();
    }

    [Fact]
    public async Task CompensateAsync_WhenInstanceIsFailed_ReturnsSuccessIdempotently()
    {
        var store = new InMemoryProcessStore<TestState>();
        var coordinator = new ProcessCoordinator<TestState>(store);
        var processId = ProcessId.NewId();
        var handler = new DummySagaHandler();
        var now = DateTimeOffset.UtcNow;

        var created = ProcessInstance<TestState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-789"),
            new TestState("Failed", -1),
            now);
        await store.SaveAsync(created);
        var failedInstance = created.Advance(
            new TestState("Failed", -1),
            ProcessStatus.Failed,
            now);

        await store.SaveAsync(failedInstance);

        // Act
        var result = await coordinator.CompensateAsync(processId, handler);

        // Assert
        result.Should().NotBeNull();
        result.SaveResult.Should().Be(ProcessSaveResult.Success);
        result.Instance.Status.Should().Be(ProcessStatus.Failed);
        handler.ExecutedCompensations.Should().BeEmpty();
    }
}
