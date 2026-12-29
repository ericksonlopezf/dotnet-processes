// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;
using Xunit;

namespace EricksonLopez.Processes.Tests.Adversarial;

[Trait("Category", "Unit")]
public sealed class Milestone1CoreAdversarialTests
{
    private sealed record SagaState(
        string Id,
        int StepNumber,
        List<string> CompensatedSteps) : IProcessState
    {
        public SagaState() : this("saga-default", 0, new List<string>()) { }
    }

    private sealed class AdversarialSagaHandler : ISaga<SagaState>, ICompensationHandler<SagaState>
    {
        public ProcessType Type => ProcessType.From("adversarial.saga");
        public ProcessVersion Version => ProcessVersion.Initial;

        public List<string> Invocations { get; } = new();
        public string? StepToThrowException { get; set; }
        public string? StepToReturnFailedResult { get; set; }

        public ValueTask<ProcessTransitionResult<SagaState>> CompensateAsync(
            SagaState currentState,
            CompensationAction action,
            ProcessContext context)
        {
            Invocations.Add(action.StepName);

            if (action.StepName == StepToThrowException)
            {
                throw new InvalidOperationException($"Simulated fault in compensation step '{action.StepName}'");
            }

            if (action.StepName == StepToReturnFailedResult)
            {
                return ValueTask.FromResult(ProcessTransitionResult<SagaState>.Fail(
                    currentState,
                    $"Explicit domain rollback rejection for '{action.StepName}'"));
            }

            var updatedCompensated = new List<string>(currentState.CompensatedSteps) { action.StepName };
            return ValueTask.FromResult(ProcessTransitionResult<SagaState>.Advance(
                currentState with
                {
                    StepNumber = currentState.StepNumber - 1,
                    CompensatedSteps = updatedCompensated
                },
                ProcessStatus.Compensating));
        }
    }

    [Fact]
    public async Task ARCH02_CompensateAsync_WhenInstanceIsCompleted_WithMultipleRecordedCompensations_ReturnsIdempotentlyWithoutMutatingStoreOrExecutingSteps()
    {
        // Arrange: A saga that completed successfully, but retains historical recorded compensation steps
        var store = new InMemoryProcessStore<SagaState>();
        var coordinator = new ProcessCoordinator<SagaState>(store);
        var processId = ProcessId.NewId();
        var handler = new AdversarialSagaHandler();
        var now = DateTimeOffset.UtcNow;

        var step1 = new CompensationStep("Step1_Payment", new { Amount = 50 }, now);
        var step2 = new CompensationStep("Step2_Inventory", new { Sku = "SKU-99" }, now);
        var step3 = new CompensationStep("Step3_Shipping", new { Tracking = "TRACK-1" }, now);

        var created = ProcessInstance<SagaState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-completed"),
            new SagaState("saga-1", 3, new List<string>()),
            now);
        await store.SaveAsync(created);
        var instance = created.Advance(
            new SagaState("saga-1", 3, new List<string>()),
            ProcessStatus.Completed,
            now,
            newCompensations: new[] { step1, step2, step3 });

        var initialRevision = instance.Revision;
        var saveResult = await store.SaveAsync(instance);
        saveResult.Should().Be(ProcessSaveResult.Success);

        // Act: Invoke CompensateAsync on the Completed instance
        var result = await coordinator.CompensateAsync(processId, handler);

        // Assert: Idempotent success returned without crashing, without mutating store, and without executing steps
        result.Should().NotBeNull();
        result.SaveResult.Should().Be(ProcessSaveResult.Success);
        result.Instance.Status.Should().Be(ProcessStatus.Completed);
        result.Instance.Revision.Should().Be(initialRevision, "Completed instance must not be modified or re-saved");
        result.Instance.RecordedCompensations.Should().HaveCount(3, "Compensation steps must remain intact on Completed instance");
        result.Effects.Should().BeEmpty();

        handler.Invocations.Should().BeEmpty("Compensation steps must never execute for an already completed process");

        // Verify database/store instance remains untouched
        var reloaded = await store.GetByIdAsync(processId);
        reloaded.Should().NotBeNull();
        reloaded!.Status.Should().Be(ProcessStatus.Completed);
        reloaded.Revision.Should().Be(initialRevision);
        reloaded.RecordedCompensations.Should().HaveCount(3);
    }

    [Fact]
    public async Task ARCH02_CompensateAsync_WhenInstanceIsFailed_ReturnsIdempotentlyWithoutMutatingStoreOrExecutingSteps()
    {
        // Arrange
        var store = new InMemoryProcessStore<SagaState>();
        var coordinator = new ProcessCoordinator<SagaState>(store);
        var processId = ProcessId.NewId();
        var handler = new AdversarialSagaHandler();
        var now = DateTimeOffset.UtcNow;

        var step1 = new CompensationStep("Step1_Payment", new { Amount = 100 }, now);
        var created = ProcessInstance<SagaState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-failed"),
            new SagaState("saga-failed", -1, new List<string>()),
            now);
        await store.SaveAsync(created);
        var instance = created.Advance(
            new SagaState("saga-failed", -1, new List<string>()),
            ProcessStatus.Failed,
            now,
            newCompensations: new[] { step1 });

        var initialRevision = instance.Revision;
        await store.SaveAsync(instance);

        // Act
        var result = await coordinator.CompensateAsync(processId, handler);

        // Assert
        result.Should().NotBeNull();
        result.SaveResult.Should().Be(ProcessSaveResult.Success);
        result.Instance.Status.Should().Be(ProcessStatus.Failed);
        result.Instance.Revision.Should().Be(initialRevision);
        handler.Invocations.Should().BeEmpty("Compensation must not run on a Failed process instance");

        var reloaded = await store.GetByIdAsync(processId);
        reloaded!.Status.Should().Be(ProcessStatus.Failed);
        reloaded.Revision.Should().Be(initialRevision);
    }

    [Fact]
    public async Task ARCH02_CompensateAsync_WhenInstanceIsCompensated_ReturnsIdempotentlyWithoutMutatingStoreOrExecutingSteps()
    {
        // Arrange
        var store = new InMemoryProcessStore<SagaState>();
        var coordinator = new ProcessCoordinator<SagaState>(store);
        var processId = ProcessId.NewId();
        var handler = new AdversarialSagaHandler();
        var now = DateTimeOffset.UtcNow;

        var created = ProcessInstance<SagaState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-comp"),
            new SagaState("saga-comp", 0, new List<string>()),
            now);
        await store.SaveAsync(created);
        var instance = created.Advance(
            new SagaState("saga-comp", 0, new List<string>()),
            ProcessStatus.Compensated,
            now);

        var initialRevision = instance.Revision;
        await store.SaveAsync(instance);

        // Act
        var result = await coordinator.CompensateAsync(processId, handler);

        // Assert
        result.Should().NotBeNull();
        result.SaveResult.Should().Be(ProcessSaveResult.Success);
        result.Instance.Status.Should().Be(ProcessStatus.Compensated);
        result.Instance.Revision.Should().Be(initialRevision);
        handler.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task ARCH02_CompensateAsync_ConcurrentInvocations_OnCompletedInstance_AreAllIdempotentAndThreadSafe()
    {
        // Arrange: 20 concurrent tasks calling CompensateAsync on the exact same Completed instance
        var store = new InMemoryProcessStore<SagaState>();
        var coordinator = new ProcessCoordinator<SagaState>(store);
        var processId = ProcessId.NewId();
        var handler = new AdversarialSagaHandler();
        var now = DateTimeOffset.UtcNow;

        var step = new CompensationStep("StepX", new { Data = 1 }, now);
        var created = ProcessInstance<SagaState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-concur"),
            new SagaState("saga-concur", 1, new List<string>()),
            now);
        await store.SaveAsync(created);
        var instance = created.Advance(
            new SagaState("saga-concur", 1, new List<string>()),
            ProcessStatus.Completed,
            now,
            newCompensations: new[] { step });

        var initialRevision = instance.Revision;
        await store.SaveAsync(instance);

        // Act: 20 concurrent invocations
        const int concurrency = 20;
        var tasks = Enumerable.Range(0, concurrency)
            .Select(_ => coordinator.CompensateAsync(processId, handler).AsTask())
            .ToArray();

        var results = await Task.WhenAll(tasks);

        // Assert: Every task received Success with Completed status, 0 exceptions, 0 handler calls
        results.Should().HaveCount(concurrency);
        foreach (var r in results)
        {
            r.SaveResult.Should().Be(ProcessSaveResult.Success);
            r.Instance.Status.Should().Be(ProcessStatus.Completed);
            r.Instance.Revision.Should().Be(initialRevision);
        }

        handler.Invocations.Should().BeEmpty("Concurrent calls must never trigger compensation");
    }

    [Fact]
    public async Task ARCH02_CompensateAsync_WhenProcessNotFound_ThrowsProcessNotFoundException()
    {
        var store = new InMemoryProcessStore<SagaState>();
        var coordinator = new ProcessCoordinator<SagaState>(store);
        var handler = new AdversarialSagaHandler();
        var missingId = ProcessId.NewId();

        Func<Task> act = async () => await coordinator.CompensateAsync(missingId, handler);

        await act.Should().ThrowAsync<ProcessNotFoundException>();
    }

    [Fact]
    public async Task RES02_MultiStepCompensation_FiveSteps_ExecutesStrictLifoAndCheckpointsCleanly()
    {
        // Arrange: 5 compensation steps registered in chronological order S1 -> S2 -> S3 -> S4 -> S5
        var store = new InMemoryProcessStore<SagaState>();
        var coordinator = new ProcessCoordinator<SagaState>(store);
        var processId = ProcessId.NewId();
        var handler = new AdversarialSagaHandler();
        var now = DateTimeOffset.UtcNow;

        var steps = Enumerable.Range(1, 5)
            .Select(i => new CompensationStep($"Step{i}", new { StepIndex = i }, now))
            .ToArray();

        var created = ProcessInstance<SagaState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-5step"),
            new SagaState("saga-5", 5, new List<string>()),
            now);
        await store.SaveAsync(created);
        var instance = created.Advance(
            new SagaState("saga-5", 5, new List<string>()),
            ProcessStatus.Running,
            now,
            newCompensations: steps);

        await store.SaveAsync(instance);

        // Act: Execute compensation
        var result = await coordinator.CompensateAsync(processId, handler);

        // Assert: Strict LIFO rollback: Step5, Step4, Step3, Step2, Step1
        result.Should().NotBeNull();
        result.SaveResult.Should().Be(ProcessSaveResult.Success);
        result.Instance.Status.Should().Be(ProcessStatus.Compensated);
        result.Instance.RecordedCompensations.Should().BeEmpty("All 5 steps should be completed and popped");

        handler.Invocations.Should().Equal("Step5", "Step4", "Step3", "Step2", "Step1");
        result.Instance.State.CompensatedSteps.Should().Equal("Step5", "Step4", "Step3", "Step2", "Step1");

        // Verify stored instance is fully Compensated with 0 recorded compensations
        var stored = await store.GetByIdAsync(processId);
        stored!.Status.Should().Be(ProcessStatus.Compensated);
        stored.RecordedCompensations.Should().BeEmpty();
    }

    [Fact]
    public async Task RES02_MultiStepCompensation_IntermediateStepThrows_CheckpointsPriorSucceededSteps_AndPreservesFailedStepDetails()
    {
        // Arrange: 5 steps. Step5 and Step4 succeed. Step3 throws an unhandled exception.
        var store = new InMemoryProcessStore<SagaState>();
        var coordinator = new ProcessCoordinator<SagaState>(store);
        var processId = ProcessId.NewId();
        var handler = new AdversarialSagaHandler
        {
            StepToThrowException = "Step3"
        };
        var now = DateTimeOffset.UtcNow;

        var steps = Enumerable.Range(1, 5)
            .Select(i => new CompensationStep($"Step{i}", new { StepIndex = i }, now))
            .ToArray();

        var created = ProcessInstance<SagaState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-fail-step3"),
            new SagaState("saga-fail-3", 5, new List<string>()),
            now);
        await store.SaveAsync(created);
        var instance = created.Advance(
            new SagaState("saga-fail-3", 5, new List<string>()),
            ProcessStatus.Running,
            now,
            newCompensations: steps);

        await store.SaveAsync(instance);

        // Act: Execute compensation until failure at Step3
        var result = await coordinator.CompensateAsync(processId, handler);

        // Assert: Status marked Failed
        result.Should().NotBeNull();
        result.SaveResult.Should().Be(ProcessSaveResult.Success);
        result.Instance.Status.Should().Be(ProcessStatus.Failed);

        // Only Step5 and Step4 were executed; Step3 failed; Step2 and Step1 were NEVER touched
        handler.Invocations.Should().Equal("Step5", "Step4", "Step3");

        // Persisted state in store must reflect:
        // - Step5 and Step4 safely popped
        // - Step3 annotated with failure details
        // - Step2 and Step1 preserved without modification
        var stored = await store.GetByIdAsync(processId);
        stored.Should().NotBeNull();
        stored!.Status.Should().Be(ProcessStatus.Failed);
        stored.RecordedCompensations.Should().HaveCount(3);

        stored.RecordedCompensations[0].StepName.Should().Be("Step1");
        stored.RecordedCompensations[0].HasFailed.Should().BeFalse();

        stored.RecordedCompensations[1].StepName.Should().Be("Step2");
        stored.RecordedCompensations[1].HasFailed.Should().BeFalse();

        var failedStep = stored.RecordedCompensations[2];
        failedStep.StepName.Should().Be("Step3");
        failedStep.HasFailed.Should().BeTrue("Failed step must record HasFailed == true");
        failedStep.FailureReason.Should().Contain("Simulated fault in compensation step 'Step3'");
        failedStep.FailedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task RES02_MultiStepCompensation_FailedSaga_SubsequentCompensateCall_DoesNotDoubleCompensateOrCorruptState()
    {
        // Arrange: SAGA failed at Step3 during previous rollback attempt
        var store = new InMemoryProcessStore<SagaState>();
        var coordinator = new ProcessCoordinator<SagaState>(store);
        var processId = ProcessId.NewId();
        var handler = new AdversarialSagaHandler
        {
            StepToThrowException = "Step3"
        };
        var now = DateTimeOffset.UtcNow;

        var steps = Enumerable.Range(1, 5)
            .Select(i => new CompensationStep($"Step{i}", new { StepIndex = i }, now))
            .ToArray();

        var created = ProcessInstance<SagaState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-double-comp-guard"),
            new SagaState("saga-guard", 5, new List<string>()),
            now);
        await store.SaveAsync(created);
        var instance = created.Advance(
            new SagaState("saga-guard", 5, new List<string>()),
            ProcessStatus.Running,
            now,
            newCompensations: steps);

        await store.SaveAsync(instance);

        // First compensation: Fails at Step3
        var firstResult = await coordinator.CompensateAsync(processId, handler);
        firstResult.Instance.Status.Should().Be(ProcessStatus.Failed);
        var revisionAfterFailure = firstResult.Instance.Revision;
        handler.Invocations.Clear();

        // Act: An operator, retry daemon, or re-delivery event calls CompensateAsync again on this Failed saga!
        var secondResult = await coordinator.CompensateAsync(processId, handler);

        // Assert: ARCH-02 prevents re-execution on terminal Failed status
        secondResult.Should().NotBeNull();
        secondResult.SaveResult.Should().Be(ProcessSaveResult.Success);
        secondResult.Instance.Status.Should().Be(ProcessStatus.Failed);
        secondResult.Instance.Revision.Should().Be(revisionAfterFailure, "Revision must not be bumped");

        // CRITICAL: Double-compensation prevented!
        handler.Invocations.Should().BeEmpty("Steps 5, 4, 3, 2, 1 must NEVER be re-executed or double-compensated!");

        // Store remains intact with exactly 3 preserved steps
        var stored = await store.GetByIdAsync(processId);
        stored!.RecordedCompensations.Should().HaveCount(3);
        stored.RecordedCompensations[^1].StepName.Should().Be("Step3");
        stored.RecordedCompensations[^1].HasFailed.Should().BeTrue();
    }

    [Fact]
    public async Task RES02_MultiStepCompensation_IntermediateStepReturnsFailedStatus_CheckpointsFailureDetails()
    {
        // Arrange: 3 steps. Step3 succeeds, Step2 returns explicit ProcessTransitionResult.Fail
        var store = new InMemoryProcessStore<SagaState>();
        var coordinator = new ProcessCoordinator<SagaState>(store);
        var processId = ProcessId.NewId();
        var handler = new AdversarialSagaHandler
        {
            StepToReturnFailedResult = "Step2"
        };
        var now = DateTimeOffset.UtcNow;

        var step1 = new CompensationStep("Step1", new { A = 1 }, now);
        var step2 = new CompensationStep("Step2", new { A = 2 }, now);
        var step3 = new CompensationStep("Step3", new { A = 3 }, now);

        var created = ProcessInstance<SagaState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-explicit-fail"),
            new SagaState("saga-fail-explicit", 3, new List<string>()),
            now);
        await store.SaveAsync(created);
        var instance = created.Advance(
            new SagaState("saga-fail-explicit", 3, new List<string>()),
            ProcessStatus.Running,
            now,
            newCompensations: new[] { step1, step2, step3 });

        await store.SaveAsync(instance);

        // Act
        var result = await coordinator.CompensateAsync(processId, handler);

        // Assert
        result.Instance.Status.Should().Be(ProcessStatus.Failed);
        handler.Invocations.Should().Equal("Step3", "Step2");

        var stored = await store.GetByIdAsync(processId);
        stored!.Status.Should().Be(ProcessStatus.Failed);
        stored.RecordedCompensations.Should().HaveCount(2);

        var failedStep = stored.RecordedCompensations[^1];
        failedStep.StepName.Should().Be("Step2");
        failedStep.HasFailed.Should().BeTrue();
        failedStep.FailureReason.Should().Contain("Explicit domain rollback rejection for 'Step2'");
    }

    [Fact]
    public void RES02_CompensationStep_WithFailure_PreservesOriginalDataAndAddsFailureAudit()
    {
        var now = DateTimeOffset.UtcNow;
        var failedTime = now.AddMinutes(2);
        var originalPayload = new { OrderId = 1234, Amount = 99.95m };

        var step = new CompensationStep("RefundOrder", originalPayload, now);
        step.HasFailed.Should().BeFalse();
        step.FailureReason.Should().BeNull();
        step.FailedAt.Should().BeNull();

        var failedStep = step.WithFailure("Payment gateway timeout 504", failedTime);

        // Immutability: original step is unchanged
        step.HasFailed.Should().BeFalse();

        // Failed step has failure metadata while preserving original step properties
        failedStep.StepName.Should().Be("RefundOrder");
        failedStep.RecordedAt.Should().Be(now);
        failedStep.HasFailed.Should().BeTrue();
        failedStep.FailureReason.Should().Be("Payment gateway timeout 504");
        failedStep.FailedAt.Should().Be(failedTime);

        // Payload extraction works seamlessly
        failedStep.Payload.Should().Be(originalPayload);
    }

    [Fact]
    public void RES02_AdvanceCompensation_WhenInstanceInTerminalState_ThrowsInvalidProcessTransitionException()
    {
        var now = DateTimeOffset.UtcNow;
        var instance = ProcessInstance<SagaState>.Create(
            ProcessId.NewId(),
            ProcessType.From("term.saga"),
            ProcessVersion.Initial,
            CorrelationId.From("corr-term"),
            new SagaState("term", 0, new List<string>()),
            now)
            .Advance(
                new SagaState("term", 0, new List<string>()),
                ProcessStatus.Completed,
                now);

        // Direct call to AdvanceCompensation on a completed instance must throw InvalidProcessTransitionException
        Action act = () => instance.AdvanceCompensation(instance.State, ProcessStatus.Compensating, now);

        act.Should().Throw<InvalidProcessTransitionException>()
            .WithMessage("*terminal status 'Completed'*");
    }
}
