// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;
using Xunit;

namespace EricksonLopez.Processes.Tests.Compensation;

[Trait("Category", "Unit")]
public sealed class SagaIncrementalCompensationTests
{
    private sealed record OrderSagaState(
        string OrderId,
        int Step,
        List<string> Checkpoints) : IProcessState
    {
        public OrderSagaState() : this("ord-1", 0, new List<string>()) { }
    }

    private sealed class MultiStepSagaHandler : ISaga<OrderSagaState>, ICompensationHandler<OrderSagaState>
    {
        public ProcessType Type => ProcessType.From("multi.step.saga");
        public ProcessVersion Version => ProcessVersion.Initial;

        public List<string> ExecutedSteps { get; } = new();
        public string? StepToThrow { get; set; }
        public string? StepToFail { get; set; }

        public ValueTask<ProcessTransitionResult<OrderSagaState>> CompensateAsync(
            OrderSagaState currentState,
            CompensationAction action,
            ProcessContext context)
        {
            ExecutedSteps.Add(action.StepName);

            if (action.StepName == StepToThrow)
            {
                throw new InvalidOperationException($"Simulated transient error during {action.StepName}");
            }

            if (action.StepName == StepToFail)
            {
                return ValueTask.FromResult(ProcessTransitionResult<OrderSagaState>.Fail(
                    currentState,
                    $"Explicit domain rollback rejection for {action.StepName}"));
            }

            var updatedCheckpoints = new List<string>(currentState.Checkpoints) { action.StepName };
            return ValueTask.FromResult(ProcessTransitionResult<OrderSagaState>.Advance(
                currentState with
                {
                    Step = currentState.Step - 1,
                    Checkpoints = updatedCheckpoints
                },
                ProcessStatus.Compensating));
        }
    }

    [Fact]
    public async Task CompensateAsync_WhenAllStepsSucceed_CheckpointsEachStepIncrementallyToCompensated()
    {
        // Arrange
        var store = new InMemoryProcessStore<OrderSagaState>();
        var coordinator = new ProcessCoordinator<OrderSagaState>(store);
        var processId = ProcessId.NewId();
        var handler = new MultiStepSagaHandler();
        var now = DateTimeOffset.UtcNow;

        var step1 = new CompensationStep("Step1_PaymentRefund", new { Amount = 100 }, now);
        var step2 = new CompensationStep("Step2_InventoryRelease", new { ItemId = 42 }, now);
        var step3 = new CompensationStep("Step3_EmailNotification", new { Email = "test@example.com" }, now);

        var created = ProcessInstance<OrderSagaState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-multi"),
            new OrderSagaState("ord-1", 3, new List<string>()),
            now);
        await store.SaveAsync(created);
        var instance = created.Advance(
            new OrderSagaState("ord-1", 3, new List<string>()),
            ProcessStatus.Running,
            now,
            newCompensations: new[] { step1, step2, step3 });

        await store.SaveAsync(instance);

        // Act: Compensate 3 steps (LIFO order: Step3, Step2, Step1)
        var result = await coordinator.CompensateAsync(processId, handler);

        // Assert
        result.Should().NotBeNull();
        result.SaveResult.Should().Be(ProcessSaveResult.Success);
        result.Instance.Status.Should().Be(ProcessStatus.Compensated);
        result.Instance.RecordedCompensations.Should().BeEmpty("All compensation steps completed and were safely popped");

        handler.ExecutedSteps.Should().Equal("Step3_EmailNotification", "Step2_InventoryRelease", "Step1_PaymentRefund");
        result.Instance.State.Checkpoints.Should().Equal("Step3_EmailNotification", "Step2_InventoryRelease", "Step1_PaymentRefund");
    }

    [Fact]
    public async Task CompensateAsync_WhenIntermediateStepThrows_CheckpointsPriorStepAndPreservesFailedAndRemainingSteps()
    {
        // Arrange
        var store = new InMemoryProcessStore<OrderSagaState>();
        var coordinator = new ProcessCoordinator<OrderSagaState>(store);
        var processId = ProcessId.NewId();
        var handler = new MultiStepSagaHandler
        {
            StepToThrow = "Step2_InventoryRelease" // Step 3 will succeed, Step 2 will throw
        };
        var now = DateTimeOffset.UtcNow;

        var step1 = new CompensationStep("Step1_PaymentRefund", new { Amount = 100 }, now);
        var step2 = new CompensationStep("Step2_InventoryRelease", new { ItemId = 42 }, now);
        var step3 = new CompensationStep("Step3_EmailNotification", new { Email = "test@example.com" }, now);

        var created = ProcessInstance<OrderSagaState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-partial"),
            new OrderSagaState("ord-1", 3, new List<string>()),
            now);
        await store.SaveAsync(created);
        var instance = created.Advance(
            new OrderSagaState("ord-1", 3, new List<string>()),
            ProcessStatus.Running,
            now,
            newCompensations: new[] { step1, step2, step3 });

        await store.SaveAsync(instance);

        // Act: Step3 succeeds, Step2 throws
        var result = await coordinator.CompensateAsync(processId, handler);

        // Assert: Status marked Failed, Step3 was checkpointed and popped, Step2 and Step1 preserved
        result.Should().NotBeNull();
        result.SaveResult.Should().Be(ProcessSaveResult.Success);
        result.Instance.Status.Should().Be(ProcessStatus.Failed);

        // The persisted store instance must also reflect this checkpointed state!
        var storedInstance = await store.GetByIdAsync(processId);
        storedInstance.Should().NotBeNull();
        storedInstance!.Status.Should().Be(ProcessStatus.Failed);

        // Step3 was popped when it succeeded; Step2 and Step1 remain
        storedInstance.RecordedCompensations.Should().HaveCount(2);
        storedInstance.RecordedCompensations[0].StepName.Should().Be("Step1_PaymentRefund");

        var failedStep = storedInstance.RecordedCompensations[1];
        failedStep.StepName.Should().Be("Step2_InventoryRelease");
        failedStep.HasFailed.Should().BeTrue("Failed step must record failure status");
        failedStep.FailureReason.Should().Contain("Simulated transient error during Step2_InventoryRelease");
        failedStep.FailedAt.Should().NotBeNull();

        // Step 1 was NEVER executed because Step 2 halted rollback
        handler.ExecutedSteps.Should().Equal("Step3_EmailNotification", "Step2_InventoryRelease");
    }

    [Fact]
    public async Task CompensateAsync_WhenIntermediateStepReturnsFailedStatus_RecordsFailureDetailsAndDoesNotLosePriorSteps()
    {
        // Arrange
        var store = new InMemoryProcessStore<OrderSagaState>();
        var coordinator = new ProcessCoordinator<OrderSagaState>(store);
        var processId = ProcessId.NewId();
        var handler = new MultiStepSagaHandler
        {
            StepToFail = "Step2_InventoryRelease"
        };
        var now = DateTimeOffset.UtcNow;

        var step1 = new CompensationStep("Step1_PaymentRefund", new { Amount = 100 }, now);
        var step2 = new CompensationStep("Step2_InventoryRelease", new { ItemId = 42 }, now);

        var created = ProcessInstance<OrderSagaState>.Create(
            processId,
            handler.Type,
            handler.Version,
            CorrelationId.From("corr-fail"),
            new OrderSagaState("ord-1", 2, new List<string>()),
            now);
        await store.SaveAsync(created);
        var instance = created.Advance(
            new OrderSagaState("ord-1", 2, new List<string>()),
            ProcessStatus.Running,
            now,
            newCompensations: new[] { step1, step2 });

        await store.SaveAsync(instance);

        // Act: Step 2 fails explicitly
        var result = await coordinator.CompensateAsync(processId, handler);

        // Assert
        result.Instance.Status.Should().Be(ProcessStatus.Failed);
        result.Instance.RecordedCompensations.Should().HaveCount(2);

        var failedStep = result.Instance.RecordedCompensations[^1];
        failedStep.StepName.Should().Be("Step2_InventoryRelease");
        failedStep.HasFailed.Should().BeTrue();
        failedStep.FailureReason.Should().Contain("Explicit domain rollback rejection for Step2_InventoryRelease");
    }
}
