// Copyright © Erickson Lopez. MIT License.
using System;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using Xunit;

namespace EricksonLopez.Processes.ArchitectureTests;

[Trait("Category", "Architecture")]
public class StorageSpiPurityTests
{
    [Fact]
    public void ISagaSnapshotRepository_ShouldHaveZeroObsoleteAndEditorBrowsableNeverAttributes()
    {
        var type = typeof(ISagaSnapshotRepository<>);

        // Verify zero Obsolete attribute per v3.0.0 repo compliance Rule 7
        var obsoleteAttr = type.GetCustomAttribute<ObsoleteAttribute>();
        obsoleteAttr.Should().BeNull("v3.0.0 enforces zero [Obsolete] attributes in src/");

        // Verify EditorBrowsable attribute
        var editorBrowsableAttr = type.GetCustomAttribute<EditorBrowsableAttribute>();
        editorBrowsableAttr.Should().NotBeNull("ISagaSnapshotRepository must be decorated with [EditorBrowsable]");
        editorBrowsableAttr!.State.Should().Be(EditorBrowsableState.Never);
    }

    [Fact]
    public void DomainInterfaces_ShouldResideInAbstractionsAssembly()
    {
        var abstractionsAssembly = typeof(ProcessId).Assembly;

        (typeof(IProcess<>).Assembly == abstractionsAssembly).Should().BeTrue();
        (typeof(IProcessHandler<,>).Assembly == abstractionsAssembly).Should().BeTrue();
        (typeof(ISaga<>).Assembly == abstractionsAssembly).Should().BeTrue();
        (typeof(ICompensationHandler<>).Assembly == abstractionsAssembly).Should().BeTrue();
        (typeof(ProcessContext).Assembly == abstractionsAssembly).Should().BeTrue();
        (typeof(ProcessTransitionResult<>).Assembly == abstractionsAssembly).Should().BeTrue();
    }

    [Fact]
    public void ProcessesAssembly_ShouldContainTypeForwardedToAttributesForDomainContracts()
    {
        var processesAssembly = typeof(ProcessDiagnostics).Assembly;

        var forwardedTypes = processesAssembly.GetForwardedTypes();

        forwardedTypes.Should().Contain(typeof(IProcess<>));
        forwardedTypes.Should().Contain(typeof(IProcessHandler<,>));
        forwardedTypes.Should().Contain(typeof(ISaga<>));
        forwardedTypes.Should().Contain(typeof(ICompensationHandler<>));
        forwardedTypes.Should().Contain(typeof(ProcessContext));
        forwardedTypes.Should().Contain(typeof(ProcessTransitionResult<>));
    }
}
