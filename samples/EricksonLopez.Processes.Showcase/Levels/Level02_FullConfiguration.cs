// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.DependencyInjection;
using EricksonLopez.Processes.SystemTextJson;
using EricksonLopez.Processes.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.Processes.Showcase.Levels;

public sealed partial class Level02_FullConfiguration : ILevel
{
    public int LevelNumber => 2;
    public string Title => "Complete Configuration, Builders & AOT Serialization";

    public async Task RunAsync()
    {
        Console.WriteLine("=== LEVEL 02: COMPLETE CONFIGURATION, OPTIONS & AOT SERIALIZATION ===");

        // 1. DI Registration with AddProcesses & AddProcessCoordinator
        var services = new ServiceCollection();
        services.AddProcesses();
        services.AddSingleton<IProcessStore<AccountVerificationState>, InMemoryProcessStore<AccountVerificationState>>();
        services.AddProcessCoordinator<AccountVerificationState>(options =>
        {
            options.MaxConcurrencyRetries = 5;
            options.InitialBackoffDelay = TimeSpan.FromMilliseconds(25);
            options.MaxCompensations = 500;
        });
        services.AddTransient<AccountVerificationProcess>();
        services.AddTransient<VerifyAccountCorrelation>();

        using var serviceProvider = services.BuildServiceProvider();
        var coordinator = serviceProvider.GetRequiredService<ProcessCoordinator<AccountVerificationState>>();
        var interfaceCoordinator = serviceProvider.GetRequiredService<IProcessCoordinator<AccountVerificationState>>();
        var process = serviceProvider.GetRequiredService<AccountVerificationProcess>();
        var correlation = serviceProvider.GetRequiredService<VerifyAccountCorrelation>();

        // 2. Execute via IProcessCoordinator.StartAsync, InitiateAsync, ResumeAsync
        var store = serviceProvider.GetRequiredService<IProcessStore<AccountVerificationState>>();
        await using (await store.BeginConnectionScopeAsync())
        {
            var startResult = await interfaceCoordinator.StartAsync(
                process,
                correlation,
                new VerifyAccountEvent(Guid.NewGuid()),
                e => AccountVerificationState.Initial(e.AccountId.ToString(), TimeProvider.System.GetUtcNow()));
            var initResult = await coordinator.InitiateAsync(
                process,
                correlation,
                new VerifyAccountEvent(Guid.NewGuid()),
                e => AccountVerificationState.Initial(e.AccountId.ToString(), TimeProvider.System.GetUtcNow()));

            var resumeId = Guid.NewGuid();
            await store.SaveAsync(ProcessInstance<AccountVerificationState>.Create(
                ProcessId.From(resumeId),
                process.Type,
                process.Version,
                CorrelationId.From(resumeId.ToString()),
                AccountVerificationState.Initial(resumeId.ToString(), DateTimeOffset.UtcNow),
                DateTimeOffset.UtcNow));

            var resumeResult = await interfaceCoordinator.ResumeAsync(process, correlation, new VerifyAccountEvent(resumeId));
            Console.WriteLine($"  Start={startResult.Instance.Status}, Initiate={initResult.Instance.Status}, Resume={resumeResult.Instance.Status}");
        }

        // 3. AOT SystemTextJsonProcessStateSerializer & both constructors
        var defaultLimitSerializer = new SystemTextJsonProcessStateSerializer<AccountVerificationState>(
            Level02JsonContext.Default.AccountVerificationState);
        var customLimitSerializer = new SystemTextJsonProcessStateSerializer<AccountVerificationState>(
            Level02JsonContext.Default.AccountVerificationState,
            maxPayloadSizeBytes: SystemTextJsonProcessStateSerializer<AccountVerificationState>.DefaultMaxPayloadSizeBytes * 2);

        var sampleState = AccountVerificationState.Initial("ACC-001", DateTimeOffset.UtcNow);
        var serialized = defaultLimitSerializer.Serialize(sampleState);
        var deserialized = customLimitSerializer.Deserialize(serialized);
        Console.WriteLine($"  AOT Serializer Limit={customLimitSerializer.MaxPayloadSizeBytes}B, Restored='{deserialized.AccountId}'");

        // 4. ProcessJsonSerializerOptions & all 7 identifier JsonConverters
        var jsonOptions = ProcessJsonSerializerOptions.Create(Level02JsonContext.Default);
        var configuredOptions = ProcessJsonSerializerOptions.Configure(new JsonSerializerOptions
        {
            TypeInfoResolver = Level02JsonContext.Default,
            WriteIndented = false
        });
        var idPayload = new DemoSerializedPayload(
            ProcessId.NewId(),
            ProcessType.From("account.verification"),
            ProcessVersion.Initial,
            Revision.Initial,
            CorrelationId.NewId(),
            CausationId.NewId(),
            MessageId.NewId());

        var configuredContext = new Level02JsonContext(configuredOptions);
        var payloadJson = JsonSerializer.Serialize(idPayload, configuredContext.DemoSerializedPayload);
        var roundTripPayload = JsonSerializer.Deserialize(payloadJson, configuredContext.DemoSerializedPayload);
        Console.WriteLine($"  JsonOptions Converters={jsonOptions.Converters.Count}/{configuredOptions.Converters.Count}, RoundTrip={roundTripPayload == idPayload}");

        // Exercise each converter directly via options with explicit converter registration
        var converterOptions = new JsonSerializerOptions();
        converterOptions.Converters.Add(new ProcessIdJsonConverter());
        converterOptions.Converters.Add(new ProcessTypeJsonConverter());
        converterOptions.Converters.Add(new ProcessVersionJsonConverter());
        converterOptions.Converters.Add(new RevisionJsonConverter());
        converterOptions.Converters.Add(new CorrelationIdJsonConverter());
        converterOptions.Converters.Add(new CausationIdJsonConverter());
        converterOptions.Converters.Add(new MessageIdJsonConverter());
        var converterContext = new Level02JsonContext(converterOptions);
        _ = JsonSerializer.Serialize(idPayload, converterContext.DemoSerializedPayload);

        // 5. ProcessRegistry & ProcessContext.Create
        var registry = new ProcessRegistry();
        registry.Register(process.Type, process.Version);
        var diRegistry = serviceProvider.GetRequiredService<IProcessRegistry>();
        Console.WriteLine($"  Registry IsRegistered={registry.IsRegistered(process.Type, process.Version)}, DI Registry={diRegistry.GetType().Name}, Count={registry.RegisteredProcesses.Count}");

        var items = new Dictionary<string, object?> { ["region"] = "us-east-1" };
        var ctx = ProcessContext.Create(idPayload.ProcessId, idPayload.CorrelationId, items: items);
        Console.WriteLine($"  ProcessContext.Create -> MessageId={ctx.MessageId}, Items={ctx.Items.Count}");

        // 6. Value objects: Parse / TryParse / factories / operators / casts
        var rawGuid = Guid.NewGuid();
        var pid = ProcessId.FromGuid(rawGuid);
        _ = ProcessId.Parse(rawGuid.ToString());
        _ = ProcessId.Parse(rawGuid.ToString(), CultureInfo.InvariantCulture);
        _ = ProcessId.TryParse(rawGuid.ToString(), CultureInfo.InvariantCulture, out _);
        _ = pid.ToGuid();
        Guid implicitGuid = pid;
        var explicitPid = (ProcessId)implicitGuid;
        _ = (ProcessId.Empty < explicitPid, ProcessId.Empty <= explicitPid, explicitPid > ProcessId.Empty, explicitPid >= ProcessId.Empty);

        var ver1 = ProcessVersion.FromInt32(1);
        var ver2 = ver1.Next();
        _ = ver2.ToInt32();
        _ = ProcessVersion.Parse("2");
        _ = ProcessVersion.TryParse("2", CultureInfo.InvariantCulture, out _);
        int implicitVer = ver2;
        var explicitVer = (ProcessVersion)implicitVer;
        _ = (ver1 < explicitVer, ver1 <= explicitVer, explicitVer > ver1, explicitVer >= ver1);

        var rev1 = Revision.FromInt64(1L);
        var rev2 = rev1.Next();
        _ = rev2.ToInt64();
        _ = Revision.Parse("2");
        _ = Revision.TryParse("2", CultureInfo.InvariantCulture, out _);
        long implicitRev = rev2;
        var explicitRev = (Revision)implicitRev;
        _ = (Revision.None < explicitRev, Revision.None <= explicitRev, explicitRev > Revision.None, explicitRev >= Revision.None);

        var cid = CorrelationId.FromString("CORR-01");
        _ = CorrelationId.FromGuid(rawGuid);
        _ = CorrelationId.Parse("CORR-01");
        _ = CorrelationId.TryParse("CORR-01", null, out _);
        var otherCid = CorrelationId.From("CORR-02");
        string implicitCid = cid;
        _ = ((CorrelationId)implicitCid < otherCid, cid <= otherCid, otherCid > cid, otherCid >= cid);

        var caid = CausationId.FromString("CAUSE-01");
        _ = CausationId.FromGuid(rawGuid);
        _ = CausationId.Parse("CAUSE-01");
        _ = CausationId.TryParse("CAUSE-01", null, out _);
        var otherCaid = CausationId.From("CAUSE-02");
        string implicitCaid = caid;
        _ = ((CausationId)implicitCaid < otherCaid, caid <= otherCaid, otherCaid > caid, otherCaid >= caid);

        var mid = MessageId.FromString("MSG-01");
        _ = MessageId.FromGuid(rawGuid);
        _ = MessageId.Parse("MSG-01");
        _ = MessageId.TryParse("MSG-01", null, out _);
        var otherMid = MessageId.From("MSG-02");
        string implicitMid = mid;
        _ = ((MessageId)implicitMid < otherMid, mid <= otherMid, otherMid > mid, otherMid >= mid);

        var ptype = ProcessType.FromString("account.verification");
        _ = ProcessType.Parse("account.verification");
        _ = ProcessType.TryParse("account.verification", null, out _);
        var otherType = ProcessType.From("z.type");
        string implicitType = ptype;
        _ = ((ProcessType)implicitType < otherType, ptype <= otherType, otherType > ptype, otherType >= ptype);

        // 7. Backoff strategies
        var d1 = ProcessCoordinator<AccountVerificationState>.DefaultBackoffStrategy(1);
        var expStrategy = ProcessCoordinator<AccountVerificationState>.CreateExponentialBackoffStrategy(TimeSpan.FromMilliseconds(20));
        Console.WriteLine($"  Backoff -> Default(1)={d1.TotalMilliseconds:F0}ms, Exponential(1)={expStrategy(1).TotalMilliseconds:F0}ms");
    }

    public sealed record AccountVerificationState(string AccountId, string Status, DateTimeOffset CreatedAt) : IProcessState
    {
        public static AccountVerificationState Initial(string accountId, DateTimeOffset now) =>
            new(accountId, "PendingVerification", now);
    }

    public sealed record VerifyAccountEvent(Guid AccountId);
    public sealed record AccountVerifiedEvent(Guid AccountId, string Status);

    public sealed record DemoSerializedPayload(
        ProcessId ProcessId,
        ProcessType ProcessType,
        ProcessVersion ProcessVersion,
        Revision Revision,
        CorrelationId CorrelationId,
        CausationId CausationId,
        MessageId MessageId);

    [JsonSerializable(typeof(AccountVerificationState))]
    [JsonSerializable(typeof(DemoSerializedPayload))]
    [JsonSerializable(typeof(ProcessId))]
    [JsonSerializable(typeof(ProcessType))]
    [JsonSerializable(typeof(ProcessVersion))]
    [JsonSerializable(typeof(Revision))]
    [JsonSerializable(typeof(CorrelationId))]
    [JsonSerializable(typeof(CausationId))]
    [JsonSerializable(typeof(MessageId))]
    internal sealed partial class Level02JsonContext : JsonSerializerContext
    {
    }

    public sealed class AccountVerificationProcess :
        IProcess<AccountVerificationState>,
        IProcessHandler<AccountVerificationState, VerifyAccountEvent>
    {
        public ProcessType Type => ProcessType.From("account.verification");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<AccountVerificationState>> HandleAsync(
            AccountVerificationState state,
            VerifyAccountEvent eventMessage,
            ProcessContext context)
        {
            var updated = state with { Status = "Verified" };
            var effect = ProcessEffect.CreateEvent(new AccountVerifiedEvent(eventMessage.AccountId, "Verified"));
            return ValueTask.FromResult(ProcessTransitionResult<AccountVerificationState>.Complete(updated, effects: [effect]));
        }
    }

    public sealed class VerifyAccountCorrelation : IProcessCorrelation<VerifyAccountEvent>
    {
        public ProcessId ExtractProcessId(VerifyAccountEvent @event) => ProcessId.From(@event.AccountId);
        public CorrelationId ExtractCorrelationId(VerifyAccountEvent @event) => CorrelationId.From(@event.AccountId.ToString());
    }
}
