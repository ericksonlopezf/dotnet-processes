// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Mediator;
using EricksonLopez.Processes.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Mediator.Tests;

public sealed class MediatorMutationCertificationTests
{
    public sealed record RawDomainCmd(string Code);
    public sealed record IntermediateAdaptedCmd(string Code) : ICommand<bool>;
    public sealed record BoolMediatorCmd(string Code) : ICommand<bool>;
    public sealed record CustomNotif(string Text) : INotification;

    [Fact]
    public void Options_NullGuardsAndTryAdaptPayloadPrecedence_AreEnforced()
    {
        var options = new MediatorProcessDispatcherOptions();

        Action mapBoolNull = () => options.MapCommand<RawDomainCmd>(null!);
        Action mapGenericNull = () => options.MapCommand<RawDomainCmd, decimal>(null!);
        Action mapNotifNull = () => options.MapNotification<RawDomainCmd>(null!);
        Action regHandlerNull = () => options.RegisterHandler<RawDomainCmd>(null!);

        mapBoolNull.Should().Throw<ArgumentNullException>();
        mapGenericNull.Should().Throw<ArgumentNullException>();
        mapNotifNull.Should().Throw<ArgumentNullException>();
        regHandlerNull.Should().Throw<ArgumentNullException>();

        // 1. No wrapper -> returns original payload
        var raw = new RawDomainCmd("A1");
        options.TryAdaptPayload(null, null).Should().BeNull();
        options.TryAdaptPayload(raw, null).Should().BeSameAs(raw);

        // 2. Options.CommandWrapper used when fallbackWrapper is null
        options.CommandWrapper = p => new CustomNotif($"OPT:{((RawDomainCmd)p).Code}");
        var fromOptWrapper = options.TryAdaptPayload(raw, fallbackWrapper: null);
        fromOptWrapper.Should().BeOfType<CustomNotif>().Which.Text.Should().Be("OPT:A1");

        // 3. Explicit fallbackWrapper (dispatcher.CommandWrapper) takes precedence over options.CommandWrapper
        var fromFallback = options.TryAdaptPayload(raw, fallbackWrapper: p => new CustomNotif($"FB:{((RawDomainCmd)p).Code}"));
        fromFallback.Should().BeOfType<CustomNotif>().Which.Text.Should().Be("FB:A1");

        // 4. Typed mapper takes precedence over both wrappers
        options.MapCommand<RawDomainCmd>(c => new BoolMediatorCmd(c.Code));
        options.TryAdaptPayload(raw, fallbackWrapper: _ => new CustomNotif("IGNORED"))
            .Should().BeOfType<BoolMediatorCmd>().Which.Code.Should().Be("A1");
    }

    [Fact]
    public async Task Dispatcher_AdaptedPayloadMatchingRegisteredCustomHandler_InvokesAdaptedCustomHandler()
    {
        var mediator = Substitute.For<IMediator>();
        var adaptedHandledCode = string.Empty;

        var options = new MediatorProcessDispatcherOptions()
            .MapCommand<RawDomainCmd>(raw => new IntermediateAdaptedCmd(raw.Code))
            .RegisterHandler<IntermediateAdaptedCmd>((_, cmd, _) =>
            {
                adaptedHandledCode = cmd.Code;
                return ValueTask.CompletedTask;
            });

        var dispatcher = new MediatorProcessDispatcher(mediator, TimeProvider.System, options);
        await dispatcher.DispatchEffectAsync(new ProcessEffect.Command(new RawDomainCmd("CHAIN-77")), ProcessId.NewId());

        adaptedHandledCode.Should().Be("CHAIN-77");
        await mediator.DidNotReceive().Send(Arg.Any<IntermediateAdaptedCmd>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ServiceCollectionExtensions_NullGuardsAndConfiguredOptionsRegistration_WorkEndToEnd()
    {
        IServiceCollection? nullServices = null;
        var configureInvokedOnNull = false;
        Action addNull1 = () => nullServices!.AddProcessesMediator();
        Action addNull2 = () => nullServices!.AddProcessesMediator(_ => configureInvokedOnNull = true);

        var services = new ServiceCollection();
        Action addNullConfigure = () => services.AddProcessesMediator(null!);

        addNull1.Should().Throw<ArgumentNullException>().WithParameterName("services");
        addNull2.Should().Throw<ArgumentNullException>().WithParameterName("services");
        configureInvokedOnNull.Should().BeFalse();
        addNullConfigure.Should().Throw<ArgumentNullException>().WithParameterName("configure");

        // CommandWrapper returning null invokes OnUnrecognizedPayload without throwing NullReferenceException
        var nullWrapMediator = Substitute.For<IMediator>();
        var nullWrapOpts = new MediatorProcessDispatcherOptions { CommandWrapper = _ => null };
        var nullWrapDispatcher = new MediatorProcessDispatcher(nullWrapMediator, TimeProvider.System, nullWrapOpts);
        object? unrecRaw = "sentinel";
        nullWrapDispatcher.OnUnrecognizedPayload = (_, _, raw) => unrecRaw = raw;
        await nullWrapDispatcher.DispatchEffectAsync(new ProcessEffect.Command(new RawDomainCmd("NULL-WRAP")), ProcessId.NewId());
        unrecRaw.Should().BeOfType<RawDomainCmd>().Which.Code.Should().Be("NULL-WRAP");

        var mediator = Substitute.For<IMediator>();
        services.AddSingleton(mediator);
        services.AddProcessesMediator(opts =>
        {
            opts.MapNotification<string>(s => new CustomNotif(s));
        });

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IMediatorProcessDispatcher>();

        await dispatcher.DispatchEffectAsync(new ProcessEffect.Event("DI-HELLO"), ProcessId.NewId());
        await mediator.Received(1).Publish(Arg.Is<CustomNotif>(n => n.Text == "DI-HELLO"), Arg.Any<CancellationToken>());
    }
}
