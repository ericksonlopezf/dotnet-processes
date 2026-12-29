// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;
using Xunit;

namespace EricksonLopez.Processes.Tests;

[Trait("Category", "Unit")]
public sealed class Milestone1EmpiricalAdversarialTests
{
    private sealed record TestOrderState(string OrderId, int Step, List<string> Checkpoints) : IProcessState
    {
        public TestOrderState() : this("ord-adv-1", 0, new List<string>()) { }
    }

    private sealed class AdversarialSagaHandler : ISaga<TestOrderState>, ICompensationHandler<TestOrderState>
    {
        public ProcessType Type => ProcessType.From("adversarial.saga");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ConcurrentQueue<string> ExecutedSteps { get; } = new();
        public HashSet<string> StepsToThrow { get; } = new(StringComparer.Ordinal);
        public HashSet<string> StepsToFail { get; } = new(StringComparer.Ordinal);

        public ValueTask<ProcessTransitionResult<TestOrderState>> CompensateAsync(
            TestOrderState currentState,
            CompensationAction action,
            ProcessContext context)
        {
            ExecutedSteps.Enqueue(action.StepName);

            if (StepsToThrow.Contains(action.StepName))
            {
                throw new InvalidOperationException($"Adversarial fault injected at step: {action.StepName}");
            }

            if (StepsToFail.Contains(action.StepName))
            {
                return ValueTask.FromResult(ProcessTransitionResult<TestOrderState>.Fail(
                    currentState,
                    $"Explicit domain rollback failure at step: {action.StepName}"));
            }

            var updatedCheckpoints = new List<string>(currentState.Checkpoints) { action.StepName };
            return ValueTask.FromResult(ProcessTransitionResult<TestOrderState>.Advance(
                currentState with
                {
                    Step = currentState.Step - 1,
                    Checkpoints = updatedCheckpoints
                },
                ProcessStatus.Compensating));
        }
    }

    [Fact]
    public async Task ARCH02_CompensateAsync_OnCompletedInstance_ConcurrentFlood_ReturnsSuccessIdempotentlyWithoutStateMutation()
    {
        // ARRANGE: Completed instance with 5 recorded compensation steps
        var store = new InMemoryProcessStore<TestOrderState>();
        var coordinator = new ProcessCoordinator<TestOrderState>(store);
        var processId = ProcessId.NewId();
        var handler = new AdversarialSagaHandler();
        var now = DateTimeOffset.UtcNow;

        var steps = Enumerable.Range(1, 5)
            .Select(i => new CompensationStep($"Step_{i}", new { Index = i }, now))
            .ToList();

        var created = ProcessInstance<TestOrderState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-completed-flood"),
            new TestOrderState("ord-1", 5, new List<string>()),
            now);
        await store.SaveAsync(created);
        var completedInstance = created.Advance(
            new TestOrderState("ord-1", 5, new List<string>()),
            ProcessStatus.Completed,
            now,
            newCompensations: steps);

        await store.SaveAsync(completedInstance);
        var initialRevision = completedInstance.Revision;

        // ACT: 50 concurrent tasks invoke CompensateAsync simultaneously on the Completed instance
        const int concurrency = 50;
        var tasks = Enumerable.Range(0, concurrency)
            .Select(_ => coordinator.CompensateAsync(processId, handler).AsTask())
            .ToArray();

        var results = await Task.WhenAll(tasks);

        // ASSERT: Zero crashes, all 50 return Success, no compensations executed, revision unchanged
        results.Should().HaveCount(concurrency);
        foreach (var res in results)
        {
            res.SaveResult.Should().Be(ProcessSaveResult.Success);
            res.Instance.Status.Should().Be(ProcessStatus.Completed);
            res.Instance.Revision.Should().Be(initialRevision);
            res.Instance.RecordedCompensations.Should().HaveCount(5, "Compensations stack must remain intact");
        }

        handler.ExecutedSteps.Should().BeEmpty("Zero compensation handlers must execute for terminal Completed instance");

        var storedInstance = await store.GetByIdAsync(processId);
        storedInstance!.Revision.Should().Be(initialRevision);
        storedInstance.Status.Should().Be(ProcessStatus.Completed);
    }

    [Theory]
    [InlineData(ProcessStatus.Completed)]
    [InlineData(ProcessStatus.Compensated)]
    [InlineData(ProcessStatus.Failed)]
    public async Task ARCH02_CompensateAsync_AllTerminalStatuses_ReturnIdempotentSuccessWithoutAdvancing(ProcessStatus terminalStatus)
    {
        var store = new InMemoryProcessStore<TestOrderState>();
        var coordinator = new ProcessCoordinator<TestOrderState>(store);
        var processId = ProcessId.NewId();
        var handler = new AdversarialSagaHandler();
        var now = DateTimeOffset.UtcNow;

        var step = new CompensationStep("Step_Terminal", new { Data = "abc" }, now);
        var created = ProcessInstance<TestOrderState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-terminal"),
            new TestOrderState("ord-1", 1, new List<string>()),
            now);
        await store.SaveAsync(created);
        var instance = created.Advance(
            new TestOrderState("ord-1", 1, new List<string>()),
            terminalStatus,
            now,
            newCompensations: terminalStatus == ProcessStatus.Compensated ? Array.Empty<CompensationStep>() : new[] { step });

        await store.SaveAsync(instance);

        // ACT
        var result = await coordinator.CompensateAsync(processId, handler);

        // ASSERT: Safe idempotent return
        result.Should().NotBeNull();
        result.SaveResult.Should().Be(ProcessSaveResult.Success);
        result.Instance.Status.Should().Be(terminalStatus);
        handler.ExecutedSteps.Should().BeEmpty();
    }

    [Fact]
    public async Task RES02_MultiStepSaga_WhenIntermediateStepThrows_PreservesStackIntegrityAndEnablesPartialRollbackRecovery()
    {
        // ARRANGE: A 5-step saga: Step 1, Step 2, Step 3, Step 4, Step 5
        // Rollback runs LIFO: Step 5 -> Step 4 -> Step 3 (throws!) -> Step 2 and Step 1 not reached yet
        var store = new InMemoryProcessStore<TestOrderState>();
        var coordinator = new ProcessCoordinator<TestOrderState>(store);
        var processId = ProcessId.NewId();
        var handler = new AdversarialSagaHandler();
        handler.StepsToThrow.Add("Step_3");

        var now = DateTimeOffset.UtcNow;
        var steps = Enumerable.Range(1, 5)
            .Select(i => new CompensationStep($"Step_{i}", new { Index = i }, now))
            .ToList();

        var created = ProcessInstance<TestOrderState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-res02"),
            new TestOrderState("ord-1", 5, new List<string>()),
            now);
        await store.SaveAsync(created);
        var initialRunning = created.Advance(
            new TestOrderState("ord-1", 5, new List<string>()),
            ProcessStatus.Running,
            now,
            newCompensations: steps);

        await store.SaveAsync(initialRunning);

        // ACT 1: Execute compensation; Step 5 and 4 succeed, Step 3 throws
        var firstAttempt = await coordinator.CompensateAsync(processId, handler);

        // ASSERT 1: Status is Failed, Step 5 and 4 are popped, Step 3 is marked with failure details
        firstAttempt.Instance.Status.Should().Be(ProcessStatus.Failed);

        var dbSnapshot1 = await store.GetByIdAsync(processId);
        dbSnapshot1.Should().NotBeNull();
        dbSnapshot1!.Status.Should().Be(ProcessStatus.Failed);
        dbSnapshot1.RecordedCompensations.Should().HaveCount(3, "Steps 5 and 4 were popped; Steps 1, 2, and failed Step 3 remain");

        // Verify remaining steps: Step 1, Step 2, Step 3
        dbSnapshot1.RecordedCompensations[0].StepName.Should().Be("Step_1");
        dbSnapshot1.RecordedCompensations[1].StepName.Should().Be("Step_2");
        dbSnapshot1.RecordedCompensations[2].StepName.Should().Be("Step_3");
        dbSnapshot1.RecordedCompensations[2].HasFailed.Should().BeTrue();
        dbSnapshot1.RecordedCompensations[2].FailureReason.Should().Contain("Adversarial fault injected at step: Step_3");
        dbSnapshot1.RecordedCompensations[2].FailedAt.Should().NotBeNull();

        // Step 1 and Step 2 were NEVER executed
        handler.ExecutedSteps.Should().Equal("Step_5", "Step_4", "Step_3");

        // ACT 2: Partial Rollback Recovery!
        // An administrative recovery action fixes the underlying issue at Step 3 and resets status to Compensating
        handler.StepsToThrow.Clear(); // Issue fixed

        // Repair Step 3 by creating an unfaulted step replacement and resetting status to Compensating
        var repairedStep3 = new CompensationStep("Step_3", new { Index = 3 }, now);
        var repairedCompensations = new List<CompensationStep>
        {
            dbSnapshot1.RecordedCompensations[0],
            dbSnapshot1.RecordedCompensations[1],
            repairedStep3
        };

        var repairedInstance = ProcessInstance<TestOrderState>.Create(
            processId,
            handler.Type,
            handler.Version,
            dbSnapshot1.CorrelationId,
            dbSnapshot1.State,
            now);

        // Advance to Compensating with repaired compensations list
        var resumedInstance = dbSnapshot1 with
        {
            Status = ProcessStatus.Compensating,
            Revision = dbSnapshot1.Revision.Next(),
            RecordedCompensations = repairedCompensations
        };
        await store.SaveAsync(resumedInstance);

        // ACT 3: Resume compensation on the repaired instance
        var secondAttempt = await coordinator.CompensateAsync(processId, handler);

        // ASSERT 3: Steps 5 and 4 were NOT double-compensated!
        // Step 3, Step 2, and Step 1 executed successfully to completion
        secondAttempt.Instance.Status.Should().Be(ProcessStatus.Compensated);
        secondAttempt.Instance.RecordedCompensations.Should().BeEmpty("All remaining steps were popped upon completion");

        var dbSnapshot2 = await store.GetByIdAsync(processId);
        dbSnapshot2!.Status.Should().Be(ProcessStatus.Compensated);
        dbSnapshot2.RecordedCompensations.Should().BeEmpty();

        // Check full execution order: Step 5, Step 4, Step 3 (failed), then Step 3 (repaired), Step 2, Step 1
        handler.ExecutedSteps.Should().Equal("Step_5", "Step_4", "Step_3", "Step_3", "Step_2", "Step_1");
    }

    [Fact]
    public async Task RES02_SingleStepSaga_WhenStepFails_PreservesStepAndMarksFailed()
    {
        // ARRANGE: 1-step saga where the only step fails
        var store = new InMemoryProcessStore<TestOrderState>();
        var coordinator = new ProcessCoordinator<TestOrderState>(store);
        var processId = ProcessId.NewId();
        var handler = new AdversarialSagaHandler();
        handler.StepsToFail.Add("OnlyStep");

        var now = DateTimeOffset.UtcNow;
        var step = new CompensationStep("OnlyStep", new { Data = "solo" }, now);

        var created = ProcessInstance<TestOrderState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-solo"),
            new TestOrderState("ord-solo", 1, new List<string>()),
            now);
        await store.SaveAsync(created);
        var instance = created.Advance(
            new TestOrderState("ord-solo", 1, new List<string>()),
            ProcessStatus.Running,
            now,
            newCompensations: new[] { step });

        await store.SaveAsync(instance);

        // ACT
        var result = await coordinator.CompensateAsync(processId, handler);

        // ASSERT
        result.Instance.Status.Should().Be(ProcessStatus.Failed);
        result.Instance.RecordedCompensations.Should().HaveCount(1);
        result.Instance.RecordedCompensations[0].StepName.Should().Be("OnlyStep");
        result.Instance.RecordedCompensations[0].HasFailed.Should().BeTrue();
        result.Instance.RecordedCompensations[0].FailureReason.Should().Contain("Explicit domain rollback failure at step: OnlyStep");

        var stored = await store.GetByIdAsync(processId);
        stored!.RecordedCompensations.Should().HaveCount(1);
        stored.RecordedCompensations[0].HasFailed.Should().BeTrue();
    }

    [Fact]
    public async Task RES02_MultiStepSaga_WhenFinalStepFails_PreservesFinalStepAndMarksFailed()
    {
        // ARRANGE: 3-step saga where Step 1 (the last to execute in LIFO order) fails
        var store = new InMemoryProcessStore<TestOrderState>();
        var coordinator = new ProcessCoordinator<TestOrderState>(store);
        var processId = ProcessId.NewId();
        var handler = new AdversarialSagaHandler();
        handler.StepsToFail.Add("Step_1");

        var now = DateTimeOffset.UtcNow;
        var steps = Enumerable.Range(1, 3)
            .Select(i => new CompensationStep($"Step_{i}", new { Index = i }, now))
            .ToList();

        var created = ProcessInstance<TestOrderState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-final-fail"),
            new TestOrderState("ord-final", 3, new List<string>()),
            now);
        await store.SaveAsync(created);
        var instance = created.Advance(
            new TestOrderState("ord-final", 3, new List<string>()),
            ProcessStatus.Running,
            now,
            newCompensations: steps);

        await store.SaveAsync(instance);

        // ACT: Step 3 succeeds, Step 2 succeeds, Step 1 fails
        var result = await coordinator.CompensateAsync(processId, handler);

        // ASSERT: Step 3 and 2 are popped, Step 1 is preserved and marked failed
        result.Instance.Status.Should().Be(ProcessStatus.Failed);
        result.Instance.RecordedCompensations.Should().HaveCount(1);
        result.Instance.RecordedCompensations[0].StepName.Should().Be("Step_1");
        result.Instance.RecordedCompensations[0].HasFailed.Should().BeTrue();

        var stored = await store.GetByIdAsync(processId);
        stored!.RecordedCompensations.Should().HaveCount(1);
        stored.RecordedCompensations[0].StepName.Should().Be("Step_1");
        stored.RecordedCompensations[0].HasFailed.Should().BeTrue();

        handler.ExecutedSteps.Should().Equal("Step_3", "Step_2", "Step_1");
    }
}
