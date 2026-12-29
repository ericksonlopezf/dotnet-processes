// Copyright © Erickson Lopez. MIT License.
using System;

namespace Microsoft.Extensions.DependencyInjection;

using EricksonLopez.Processes.Mediator;
using Microsoft.Extensions.DependencyInjection.Extensions;

/// <summary>
/// Provides extension methods for registering mediator process dispatcher services with <see cref="IServiceCollection"/>.
/// </summary>
public static class ProcessMediatorServiceCollectionExtensions
{
    /// <summary>
    /// Registers the <see cref="IMediatorProcessDispatcher"/> implementation into the service collection.
    /// </summary>
    /// <remarks>
    /// Registers <see cref="IMediatorProcessDispatcher"/> with <see cref="ServiceLifetime.Scoped"/> lifetime using
    /// idempotent <c>TryAddScoped</c> semantics.
    /// </remarks>
    /// <param name="services">The target service collection.</param>
    /// <returns>The <paramref name="services"/> instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddProcessesMediator(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped<IMediatorProcessDispatcher, MediatorProcessDispatcher>();
        return services;
    }

    /// <summary>
    /// Registers the <see cref="IMediatorProcessDispatcher"/> implementation and configures decoupled payload adaptation options.
    /// </summary>
    /// <remarks>
    /// Registers the configured <see cref="MediatorProcessDispatcherOptions"/> instance as a <see cref="ServiceLifetime.Singleton"/>
    /// and <see cref="IMediatorProcessDispatcher"/> with <see cref="ServiceLifetime.Scoped"/> lifetime using <c>TryAddScoped</c>.
    /// </remarks>
    /// <param name="services">The target service collection.</param>
    /// <param name="configure">A delegate to configure <see cref="MediatorProcessDispatcherOptions"/>.</param>
    /// <returns>The <paramref name="services"/> instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="configure"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddProcessesMediator(
        this IServiceCollection services,
        Action<MediatorProcessDispatcherOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new MediatorProcessDispatcherOptions();
        configure(options);
        services.AddSingleton(options);
        services.TryAddScoped<IMediatorProcessDispatcher, MediatorProcessDispatcher>();
        return services;
    }
}
