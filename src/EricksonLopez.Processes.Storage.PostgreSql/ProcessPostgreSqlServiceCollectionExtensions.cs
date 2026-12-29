// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics.CodeAnalysis;
using EricksonLopez.Processes.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace EricksonLopez.Processes.Storage.PostgreSql;

/// <summary>
/// Provides extension methods for registering PostgreSQL process store persistence with an <see cref="IServiceCollection"/>.
/// </summary>
public static class ProcessPostgreSqlServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgreSqlProcessStore{TState}"/> as the implementation of <see cref="IProcessStore{TState}"/> in the service collection.
    /// </summary>
    /// <remarks>
    /// Registers <see cref="IProcessStore{TState}"/> with <see cref="ServiceLifetime.Singleton"/> lifetime using
    /// idempotent <c>TryAddSingleton</c> semantics.
    /// </remarks>
    /// <typeparam name="TState">The strongly typed domain state type.</typeparam>
    /// <param name="services">The target service collection.</param>
    /// <param name="connectionString">The PostgreSQL database connection string.</param>
    /// <param name="tableName">The table name for process records (defaults to <c>process_instances</c>).</param>
    /// <returns>The <paramref name="services"/> instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="connectionString"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or consists only of white-space characters.</exception>
    public static IServiceCollection AddPostgreSqlProcessStore<TState>(
        this IServiceCollection services,
        string connectionString,
        string tableName = "process_instances")
        where TState : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.TryAddSingleton<IProcessStore<TState>>(sp =>
        {
            var serializer = sp.GetRequiredService<IProcessStateSerializer<TState>>();
            var logger = sp.GetService<ILogger<PostgreSqlProcessStore<TState>>>();
            var projectionWriter = sp.GetService<IProcessProjectionWriter<TState>>();
            return new PostgreSqlProcessStore<TState>(connectionString, serializer, tableName, logger, projectionWriter);
        });

        return services;
    }

    /// <summary>
    /// Registers an <see cref="IProcessProjectionWriter{TState}"/> implementation so <see cref="PostgreSqlProcessStore{TState}"/> writes relational projections inside the same persistence transaction.
    /// </summary>
    /// <remarks>
    /// Registers <see cref="IProcessProjectionWriter{TState}"/> with <see cref="ServiceLifetime.Singleton"/> lifetime using
    /// idempotent <c>TryAddSingleton</c> semantics.
    /// </remarks>
    /// <typeparam name="TState">The strongly typed domain state type.</typeparam>
    /// <typeparam name="TWriter">The concrete projection writer implementation.</typeparam>
    /// <param name="services">The target service collection.</param>
    /// <returns>The <paramref name="services"/> instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddPostgreSqlProcessProjectionWriter<
        TState,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TWriter>(
        this IServiceCollection services)
        where TState : notnull
        where TWriter : class, IProcessProjectionWriter<TState>
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IProcessProjectionWriter<TState>, TWriter>();
        return services;
    }

    /// <summary>
    /// Registers <see cref="PostgreSqlProcessSweeper{TState}"/> for advisory-lock coordinated (<c>pg_try_advisory_xact_lock</c>) background recovery of stale process instances.
    /// </summary>
    /// <remarks>
    /// Registers <see cref="PostgreSqlProcessSweeper{TState}"/> with <see cref="ServiceLifetime.Singleton"/> lifetime using
    /// idempotent <c>TryAddSingleton</c> semantics.
    /// </remarks>
    /// <typeparam name="TState">The strongly typed domain state type.</typeparam>
    /// <param name="services">The target service collection.</param>
    /// <param name="connectionString">The PostgreSQL database connection string.</param>
    /// <param name="configureOptions">Optional action to configure sweeper thresholds, batch size, lock key, and table name.</param>
    /// <returns>The <paramref name="services"/> instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is <see langword="null"/> or white-space.</exception>
    public static IServiceCollection AddPostgreSqlProcessSweeper<TState>(
        this IServiceCollection services,
        string connectionString,
        Action<PostgreSqlProcessSweeperOptions>? configureOptions = null)
        where TState : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var options = new PostgreSqlProcessSweeperOptions();
        configureOptions?.Invoke(options);

        services.TryAddSingleton(sp =>
        {
            var serializer = sp.GetRequiredService<IProcessStateSerializer<TState>>();
            var timeProvider = sp.GetService<TimeProvider>();
            var logger = sp.GetService<ILogger<PostgreSqlProcessSweeper<TState>>>();
            return new PostgreSqlProcessSweeper<TState>(connectionString, serializer, options, timeProvider, logger);
        });

        return services;
    }
}
