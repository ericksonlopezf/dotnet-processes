// Copyright © Erickson Lopez. MIT License.
using System;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Storage.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace EricksonLopez.Processes.Storage.Sqlite;

/// <summary>
/// Provides extension methods for registering SQLite process store persistence with an <see cref="IServiceCollection"/>.
/// </summary>
public static class ProcessSqliteServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="SqliteProcessStore{TState}"/> as the implementation of <see cref="IProcessStore{TState}"/> in the service collection.
    /// </summary>
    /// <remarks>
    /// Registers <see cref="IProcessStore{TState}"/> with <see cref="ServiceLifetime.Singleton"/> lifetime using
    /// idempotent <c>TryAddSingleton</c> semantics.
    /// </remarks>
    /// <typeparam name="TState">The strongly typed domain state type.</typeparam>
    /// <param name="services">The target service collection.</param>
    /// <param name="connectionString">The SQLite database connection string.</param>
    /// <param name="tableName">The table name for process records (defaults to <c>ProcessInstances</c>).</param>
    /// <returns>The <paramref name="services"/> instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="connectionString"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or consists only of white-space characters.</exception>
    public static IServiceCollection AddSqliteProcessStore<TState>(
        this IServiceCollection services,
        string connectionString,
        string tableName = "ProcessInstances")
        where TState : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.TryAddSingleton<IProcessStore<TState>>(sp =>
        {
            var serializer = sp.GetRequiredService<IProcessStateSerializer<TState>>();
            var logger = sp.GetService<ILogger<SqliteProcessStore<TState>>>();
            return new SqliteProcessStore<TState>(connectionString, serializer, tableName, logger);
        });

        return services;
    }
}
