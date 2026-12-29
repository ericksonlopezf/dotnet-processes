// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;

namespace EricksonLopez.Processes.Showcase.Levels;

public sealed class Level01_QuickStart : ILevel
{
    public int LevelNumber => 1;
    public string Title => "Quick Start (Minimal Functional Process)";

    public async Task RunAsync()
    {
        Console.WriteLine("=== LEVEL 01: QUICK START ===");

        var store = new InMemoryProcessStore<UserOnboardingState>();
        var coordinator = new ProcessCoordinator<UserOnboardingState>(store);
        var process = new UserOnboardingProcess();
        var correlation = new UserRegisteredCorrelation();

        var userId = Guid.NewGuid();
        var @event = new UserRegisteredEvent(userId, "ada.lovelace@example.com");

        var result = await coordinator.ExecuteAsync(
            handler: process,
            correlation: correlation,
            eventMessage: @event,
            initialStateFactory: e => UserOnboardingState.Initial(e.UserId.ToString(), e.Email),
            canInitiate: true);

        Console.WriteLine($"  Process Type:     {process.Type}");
        Console.WriteLine($"  IsSuccess:        {result.IsSuccess}");
        Console.WriteLine($"  Status:           {result.Instance.Status}");
        Console.WriteLine($"  Revision:         {result.Instance.Revision.Value}");
        Console.WriteLine($"  WelcomeEmailSent: {result.Instance.State.WelcomeEmailSent}");
        Console.WriteLine($"  Emitted Effects:  {result.Effects.Count} ({result.Effects[0].GetType().Name})");
    }

    public sealed record UserOnboardingState(
        string UserId,
        string Email,
        bool WelcomeEmailSent,
        DateTimeOffset? CompletedAt) : IProcessState
    {
        public static UserOnboardingState Initial(string userId, string email) =>
            new(userId, email, false, null);
    }

    public sealed record UserRegisteredEvent(Guid UserId, string Email);
    public sealed record SendWelcomeEmailCommand(string Action, string To);

    public sealed class UserOnboardingProcess :
        IProcess<UserOnboardingState>,
        IProcessHandler<UserOnboardingState, UserRegisteredEvent>
    {
        public ProcessType Type => ProcessType.From("user.onboarding");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<UserOnboardingState>> HandleAsync(
            UserOnboardingState state,
            UserRegisteredEvent eventMessage,
            ProcessContext context)
        {
            var updatedState = state with
            {
                UserId = eventMessage.UserId.ToString(),
                Email = eventMessage.Email,
                WelcomeEmailSent = true,
                CompletedAt = context.Now
            };

            var effect = ProcessEffect.CreateCommand(new SendWelcomeEmailCommand("SendWelcomeEmail", eventMessage.Email));

            return ValueTask.FromResult(ProcessTransitionResult<UserOnboardingState>.Complete(
                updatedState,
                effects: [effect]));
        }
    }

    public sealed class UserRegisteredCorrelation : IProcessCorrelation<UserRegisteredEvent>
    {
        public ProcessId ExtractProcessId(UserRegisteredEvent @event) => ProcessId.From(@event.UserId);
        public CorrelationId ExtractCorrelationId(UserRegisteredEvent @event) => CorrelationId.From(@event.UserId.ToString());
    }
}
