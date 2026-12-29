// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Analyzers;
using EricksonLopez.Processes.DependencyInjection;
using EricksonLopez.Processes.Events;
using EricksonLopez.Processes.Generator;
using EricksonLopez.Processes.Mediator;
using EricksonLopez.Processes.Outbox;
using EricksonLopez.Processes.Storage.MariaDb;
using EricksonLopez.Processes.Storage.MySql;
using EricksonLopez.Processes.Storage.Oracle;
using EricksonLopez.Processes.Storage.PostgreSql;
using EricksonLopez.Processes.Storage.Sqlite;
using EricksonLopez.Processes.Storage.SqlServer;
using EricksonLopez.Processes.SystemTextJson;
using EricksonLopez.Processes.Testing;
using Xunit;

namespace EricksonLopez.Processes.ArchitectureTests;

[Trait("Category", "Architecture")]
public class ArchitectureBoundaryTests
{
    private static void AssertNonEmptyAndClean(Assembly assembly, params string[] forbiddenDependencies)
    {
        var types = assembly.GetTypes()
            .Where(t => t.Namespace is null || !t.Namespace.StartsWith("Coverlet.Core.Instrumentation.Tracker", StringComparison.Ordinal))
            .ToList();

        types.Should().NotBeEmpty($"Assembly '{assembly.GetName().Name}' must expose production types so architecture assertions are non-vacuous.");

        var violatingRefs = assembly.GetReferencedAssemblies()
            .Select(r => r.Name)
            .Where(name => !string.IsNullOrEmpty(name) && forbiddenDependencies.Any(f => MatchesPrefix(name!, f)))
            .ToList();

        var failingTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in types)
        {
            var inspected = new HashSet<Type>();
            CollectReferencedTypes(type, inspected);
            foreach (var refType in inspected)
            {
                if (refType.Assembly == assembly)
                {
                    continue;
                }

                string? asmName = refType.Assembly.GetName().Name;
                string? ns = refType.Namespace;
                string? fullName = refType.FullName;
                if (forbiddenDependencies.Any(f =>
                    (asmName is not null && MatchesPrefix(asmName, f)) ||
                    (ns is not null && MatchesPrefix(ns, f)) ||
                    (fullName is not null && MatchesPrefix(fullName, f))))
                {
                    failingTypes.Add(type.FullName ?? type.Name);
                }
            }
        }

        (violatingRefs.Count == 0 && failingTypes.Count == 0).Should().BeTrue(
            $"Assembly '{assembly.GetName().Name}' violated dependency boundaries (refs: [{string.Join(", ", violatingRefs)}]; types: [{string.Join(", ", failingTypes)}])");
    }

    private static bool MatchesPrefix(string candidate, string forbiddenPrefix) =>
        string.Equals(candidate, forbiddenPrefix, StringComparison.Ordinal) ||
        candidate.StartsWith(forbiddenPrefix + ".", StringComparison.Ordinal);

    private static void CollectReferencedTypes(Type rootType, HashSet<Type> collected)
    {
        const BindingFlags AllDeclared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        UnwrapType(rootType.BaseType, collected);
        foreach (var iface in rootType.GetInterfaces())
        {
            UnwrapType(iface, collected);
        }

        foreach (var attr in rootType.CustomAttributes)
        {
            UnwrapType(attr.AttributeType, collected);
        }

        foreach (var field in rootType.GetFields(AllDeclared))
        {
            UnwrapType(field.FieldType, collected);
        }

        foreach (var prop in rootType.GetProperties(AllDeclared))
        {
            UnwrapType(prop.PropertyType, collected);
        }

        foreach (var ctor in rootType.GetConstructors(AllDeclared))
        {
            foreach (var param in ctor.GetParameters())
            {
                UnwrapType(param.ParameterType, collected);
            }
        }

        foreach (var method in rootType.GetMethods(AllDeclared))
        {
            UnwrapType(method.ReturnType, collected);
            foreach (var param in method.GetParameters())
            {
                UnwrapType(param.ParameterType, collected);
            }
        }
    }

    private static void UnwrapType(Type? type, HashSet<Type> collected)
    {
        if (type is null || type.IsGenericParameter)
        {
            return;
        }

        if (type.IsArray || type.IsByRef || type.IsPointer)
        {
            UnwrapType(type.GetElementType(), collected);
            return;
        }

        if (!collected.Add(type))
        {
            return;
        }

        if (type.IsGenericType)
        {
            UnwrapType(type.GetGenericTypeDefinition(), collected);
            foreach (var arg in type.GetGenericArguments())
            {
                UnwrapType(arg, collected);
            }
        }
    }

    [Fact]
    public void AbstractionsAssembly_ShouldNotDependOn_ForbiddenInfrastructure()
    {
        AssertNonEmptyAndClean(
            typeof(ProcessId).Assembly,
            "Microsoft.EntityFrameworkCore",
            "Dapper",
            "RabbitMQ.Client",
            "Confluent.Kafka",
            "Microsoft.AspNetCore",
            "System.Reflection.Emit",
            "EricksonLopez.Events.Contracts",
            "EricksonLopez.Events");

        typeof(ProcessId).Assembly.GetReferencedAssemblies()
            .Where(a => a.Name is not null && a.Name.StartsWith("EricksonLopez.", StringComparison.Ordinal))
            .Should()
            .BeEmpty("Tier 1 Abstractions must have zero EricksonLopez.* assembly references");
    }

    [Fact]
    public void AbstractionsAssembly_ShouldNotDependOn_EventsContracts()
    {
        AssertNonEmptyAndClean(
            typeof(ProcessId).Assembly,
            "EricksonLopez.Events.Contracts",
            "EricksonLopez.Events");
    }

    [Fact]
    public void AbstractionsAssembly_ShouldNotDependOn_OtherProcessesAssemblies()
    {
        AssertNonEmptyAndClean(
            typeof(ProcessId).Assembly,
            "EricksonLopez.Processes.Execution",
            "EricksonLopez.Processes.Compensation",
            "EricksonLopez.Processes.Migration",
            "EricksonLopez.Processes.Registry",
            "EricksonLopez.Processes.Diagnostics",
            "EricksonLopez.Processes.DependencyInjection",
            "EricksonLopez.Processes.Storage.Sqlite",
            "EricksonLopez.Processes.Storage.MySql",
            "EricksonLopez.Processes.Storage.MariaDb",
            "EricksonLopez.Processes.Storage.PostgreSql",
            "EricksonLopez.Processes.Storage.SqlServer",
            "EricksonLopez.Processes.Storage.Oracle",
            "EricksonLopez.Processes.SystemTextJson",
            "EricksonLopez.Processes.Testing",
            "EricksonLopez.Processes.Mediator",
            "EricksonLopez.Processes.Events",
            "EricksonLopez.Processes.Outbox");
    }

    [Fact]
    public void CoreProcessesAssembly_ShouldNotDependOn_ForbiddenInfrastructure()
    {
        var coreAssembly = typeof(ProcessCoordinator<>).Assembly;
        coreAssembly.GetName().Name.Should().Be("EricksonLopez.Processes");

        AssertNonEmptyAndClean(
            coreAssembly,
            "Microsoft.EntityFrameworkCore",
            "Dapper",
            "RabbitMQ.Client",
            "Confluent.Kafka",
            "Microsoft.AspNetCore",
            "System.Reflection.Emit",
            "EricksonLopez.Processes.DependencyInjection",
            "EricksonLopez.Processes.Storage",
            "EricksonLopez.Processes.Events",
            "EricksonLopez.Processes.Mediator",
            "EricksonLopez.Processes.Outbox",
            "EricksonLopez.Processes.Testing");
    }

    [Fact]
    public void DependencyInjectionAndTestingAssemblies_ShouldRespectTierBoundaries()
    {
        AssertNonEmptyAndClean(
            typeof(ServiceCollectionExtensions).Assembly,
            "EricksonLopez.Processes.Storage",
            "EricksonLopez.Processes.Events",
            "EricksonLopez.Processes.Mediator",
            "EricksonLopez.Processes.Outbox",
            "EricksonLopez.Processes.Testing",
            "Dapper",
            "Microsoft.EntityFrameworkCore");

        AssertNonEmptyAndClean(
            typeof(InMemoryProcessStore<>).Assembly,
            "EricksonLopez.Processes.Storage",
            "EricksonLopez.Processes.Events",
            "EricksonLopez.Processes.Mediator",
            "EricksonLopez.Processes.Outbox",
            "Dapper",
            "Microsoft.EntityFrameworkCore");
    }

    [Fact]
    public void StorageSqliteAssembly_ShouldNotDependOn_ForbiddenInfrastructure()
    {
        AssertNonEmptyAndClean(
            typeof(SqliteProcessStore<>).Assembly,
            "EricksonLopez.Processes.DependencyInjection",
            "EricksonLopez.Processes.Storage.PostgreSql",
            "EricksonLopez.Processes.Storage.SqlServer",
            "EricksonLopez.Processes.Storage.MySql",
            "EricksonLopez.Processes.Storage.MariaDb",
            "EricksonLopez.Processes.Storage.Oracle",
            "EricksonLopez.Processes.Events",
            "EricksonLopez.Processes.Mediator",
            "EricksonLopez.Processes.Outbox",
            "EricksonLopez.Processes.Testing",
            "Microsoft.EntityFrameworkCore",
            "Dapper",
            "RabbitMQ.Client",
            "Confluent.Kafka",
            "Microsoft.AspNetCore");
    }

    [Fact]
    public void StorageMySqlAssembly_ShouldNotDependOn_ForbiddenInfrastructure()
    {
        AssertNonEmptyAndClean(
            typeof(MySqlProcessStore<>).Assembly,
            "EricksonLopez.Processes.DependencyInjection",
            "EricksonLopez.Processes.Storage.PostgreSql",
            "EricksonLopez.Processes.Storage.SqlServer",
            "EricksonLopez.Processes.Storage.Sqlite",
            "EricksonLopez.Processes.Storage.MariaDb",
            "EricksonLopez.Processes.Storage.Oracle",
            "EricksonLopez.Processes.Events",
            "EricksonLopez.Processes.Mediator",
            "EricksonLopez.Processes.Outbox",
            "EricksonLopez.Processes.Testing",
            "Microsoft.EntityFrameworkCore",
            "Dapper",
            "RabbitMQ.Client",
            "Confluent.Kafka",
            "Microsoft.AspNetCore");
    }

    [Fact]
    public void StorageMariaDbAssembly_ShouldNotDependOn_ForbiddenInfrastructure()
    {
        AssertNonEmptyAndClean(
            typeof(MariaDbProcessStore<>).Assembly,
            "EricksonLopez.Processes.DependencyInjection",
            "EricksonLopez.Processes.Storage.PostgreSql",
            "EricksonLopez.Processes.Storage.SqlServer",
            "EricksonLopez.Processes.Storage.Sqlite",
            "EricksonLopez.Processes.Storage.MySql",
            "EricksonLopez.Processes.Storage.Oracle",
            "EricksonLopez.Processes.Events",
            "EricksonLopez.Processes.Mediator",
            "EricksonLopez.Processes.Outbox",
            "EricksonLopez.Processes.Testing",
            "Microsoft.EntityFrameworkCore",
            "Dapper",
            "RabbitMQ.Client",
            "Confluent.Kafka",
            "Microsoft.AspNetCore");
    }

    [Fact]
    public void StoragePostgreSqlAssembly_ShouldNotDependOn_ForbiddenInfrastructure()
    {
        AssertNonEmptyAndClean(
            typeof(PostgreSqlProcessStore<>).Assembly,
            "EricksonLopez.Processes.DependencyInjection",
            "EricksonLopez.Processes.Storage.SqlServer",
            "EricksonLopez.Processes.Storage.Sqlite",
            "EricksonLopez.Processes.Storage.MySql",
            "EricksonLopez.Processes.Storage.MariaDb",
            "EricksonLopez.Processes.Storage.Oracle",
            "EricksonLopez.Processes.Events",
            "EricksonLopez.Processes.Mediator",
            "EricksonLopez.Processes.Outbox",
            "EricksonLopez.Processes.Testing",
            "Microsoft.EntityFrameworkCore",
            "Dapper",
            "RabbitMQ.Client",
            "Confluent.Kafka",
            "Microsoft.AspNetCore");
    }

    [Fact]
    public void StorageSqlServerAssembly_ShouldNotDependOn_ForbiddenInfrastructure()
    {
        AssertNonEmptyAndClean(
            typeof(SqlServerProcessStore<>).Assembly,
            "EricksonLopez.Processes.DependencyInjection",
            "EricksonLopez.Processes.Storage.PostgreSql",
            "EricksonLopez.Processes.Storage.Sqlite",
            "EricksonLopez.Processes.Storage.MySql",
            "EricksonLopez.Processes.Storage.MariaDb",
            "EricksonLopez.Processes.Storage.Oracle",
            "EricksonLopez.Processes.Events",
            "EricksonLopez.Processes.Mediator",
            "EricksonLopez.Processes.Outbox",
            "EricksonLopez.Processes.Testing",
            "Microsoft.EntityFrameworkCore",
            "Dapper",
            "RabbitMQ.Client",
            "Confluent.Kafka",
            "Microsoft.AspNetCore");
    }

    [Fact]
    public void StorageOracleAssembly_ShouldNotDependOn_ForbiddenInfrastructure()
    {
        AssertNonEmptyAndClean(
            typeof(OracleProcessStore<>).Assembly,
            "EricksonLopez.Processes.DependencyInjection",
            "EricksonLopez.Processes.Storage.PostgreSql",
            "EricksonLopez.Processes.Storage.SqlServer",
            "EricksonLopez.Processes.Storage.Sqlite",
            "EricksonLopez.Processes.Storage.MySql",
            "EricksonLopez.Processes.Storage.MariaDb",
            "EricksonLopez.Processes.Events",
            "EricksonLopez.Processes.Mediator",
            "EricksonLopez.Processes.Outbox",
            "EricksonLopez.Processes.Testing",
            "Microsoft.EntityFrameworkCore",
            "Dapper",
            "RabbitMQ.Client",
            "Confluent.Kafka",
            "Microsoft.AspNetCore");
    }

    [Fact]
    public void SystemTextJsonAssembly_ShouldNotDependOn_StorageOrExternalBrokers()
    {
        AssertNonEmptyAndClean(
            typeof(SystemTextJsonProcessStateSerializer<>).Assembly,
            "EricksonLopez.Processes.Storage.Sqlite",
            "EricksonLopez.Processes.Storage.MySql",
            "EricksonLopez.Processes.Storage.MariaDb",
            "EricksonLopez.Processes.Storage.PostgreSql",
            "EricksonLopez.Processes.Storage.SqlServer",
            "EricksonLopez.Processes.Storage.Oracle",
            "Npgsql",
            "Microsoft.Data.SqlClient",
            "MySqlConnector",
            "Oracle.ManagedDataAccess.Client",
            "Dapper");
    }

    [Fact]
    public void IntegrationEventsAssembly_ShouldOnlyDependOn_AbstractionsAndEventsContracts()
    {
        AssertNonEmptyAndClean(
            typeof(EventProcessDispatcher).Assembly,
            "EricksonLopez.Processes.Storage",
            "EricksonLopez.Processes.Mediator",
            "EricksonLopez.Processes.Outbox",
            "EricksonLopez.Processes.Testing");
    }

    [Fact]
    public void IntegrationMediatorAssembly_ShouldOnlyDependOn_Abstractions()
    {
        AssertNonEmptyAndClean(
            typeof(MediatorProcessDispatcher).Assembly,
            "EricksonLopez.Processes.Storage",
            "EricksonLopez.Processes.Events",
            "EricksonLopez.Processes.Outbox",
            "EricksonLopez.Processes.Testing");
    }

    [Fact]
    public void IntegrationOutboxAssembly_ShouldOnlyDependOn_Abstractions()
    {
        AssertNonEmptyAndClean(
            typeof(OutboxProcessDispatcher).Assembly,
            "EricksonLopez.Processes.Storage",
            "EricksonLopez.Processes.Events",
            "EricksonLopez.Processes.Mediator",
            "EricksonLopez.Processes.Testing");
    }

    [Theory]
    [InlineData(typeof(ProcessId))]
    [InlineData(typeof(CorrelationId))]
    [InlineData(typeof(CausationId))]
    [InlineData(typeof(MessageId))]
    [InlineData(typeof(ProcessType))]
    [InlineData(typeof(ProcessVersion))]
    [InlineData(typeof(Revision))]
    [InlineData(typeof(CompositeCorrelationKey))]
    public void ValueObjectStructs_ShouldBeValueTypesAndImplementRequiredInterfaces(Type type)
    {
        type.IsValueType.Should().BeTrue();
        typeof(ISpanFormattable).IsAssignableFrom(type).Should().BeTrue();
        typeof(IFormattable).IsAssignableFrom(type).Should().BeTrue();

        var interfaces = type.GetInterfaces();
        interfaces.Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ISpanParsable<>)).Should().BeTrue();
        interfaces.Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEquatable<>)).Should().BeTrue();

        if (type != typeof(CompositeCorrelationKey))
        {
            typeof(IComparable).IsAssignableFrom(type).Should().BeTrue();
            interfaces.Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IComparable<>)).Should().BeTrue();
        }
    }

    [Theory]
    [InlineData(typeof(ProcessInstance<>))]
    [InlineData(typeof(ProcessTransitionResult<>))]
    [InlineData(typeof(ProcessExecutionResult<>))]
    public void CoreModelRecords_ShouldBeSealedClasses(Type genericTypeDef)
    {
        genericTypeDef.IsClass.Should().BeTrue();
        genericTypeDef.IsSealed.Should().BeTrue();
    }

    [Theory]
    [InlineData(typeof(ProcessNotFoundException))]
    [InlineData(typeof(ConcurrencyConflictException))]
    [InlineData(typeof(InvalidProcessTransitionException))]
    [InlineData(typeof(CompensationFailedException))]
    public void DomainExceptions_ShouldInheritFromProcessException(Type exceptionType)
    {
        typeof(ProcessException).IsAssignableFrom(exceptionType).Should().BeTrue();
    }

    [Fact]
    public void AllSixteenProductionAssemblies_ShouldHaveZeroObsoleteAttributes()
    {
        var assemblies = new[]
        {
            typeof(ProcessId).Assembly,
            typeof(ProcessCoordinator<>).Assembly,
            typeof(ProcessSourceGenerator).Assembly,
            typeof(ProcessTransitionAnalyzer).Assembly,
            typeof(ServiceCollectionExtensions).Assembly,
            typeof(SystemTextJsonProcessStateSerializer<>).Assembly,
            typeof(SqliteProcessStore<>).Assembly,
            typeof(SqlServerProcessStore<>).Assembly,
            typeof(PostgreSqlProcessStore<>).Assembly,
            typeof(MySqlProcessStore<>).Assembly,
            typeof(MariaDbProcessStore<>).Assembly,
            typeof(OracleProcessStore<>).Assembly,
            typeof(EventProcessDispatcher).Assembly,
            typeof(MediatorProcessDispatcher).Assembly,
            typeof(OutboxProcessDispatcher).Assembly,
            typeof(InMemoryProcessStore<>).Assembly
        };

        assemblies.Distinct().Should().HaveCount(16, "all 16 production assemblies in src/ must be audited");

        foreach (var assembly in assemblies)
        {
            var typesWithObsolete = assembly.GetTypes()
                .Where(t => (t.GetCustomAttributes(typeof(ObsoleteAttribute), inherit: false).Length > 0 &&
                             t.GetCustomAttributesData().All(a => a.AttributeType.Name != "CompilerFeatureRequiredAttribute")) ||
                            t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                             .Any(m => m.GetCustomAttributes(typeof(ObsoleteAttribute), inherit: false).Length > 0 &&
                                       m.GetCustomAttributesData().All(a => a.AttributeType.Name != "CompilerFeatureRequiredAttribute")))
                .ToList();

            typesWithObsolete.Should().BeEmpty($"Assembly '{assembly.GetName().Name}' must contain zero [Obsolete] types or members.");
        }
    }
}
