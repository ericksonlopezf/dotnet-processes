// Copyright © Erickson Lopez. MIT License.
using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EricksonLopez.Processes.Events;

/// <summary>
/// Provides extension methods for registering event process dispatcher services with dependency injection.
/// </summary>
public static class ProcessEventsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the <see cref="EventProcessDispatcher"/> implementation of <see cref="IEventProcessDispatcher"/> into the service collection.
    /// </summary>
    /// <remarks>
    /// Registers <see cref="IEventProcessDispatcher"/> with <see cref="ServiceLifetime.Singleton"/> lifetime using
    /// idempotent <c>TryAddSingleton</c> semantics.
    /// </remarks>
    /// <param name="services">The target service collection.</param>
    /// <returns>The <paramref name="services"/> instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddProcessEventsDispatcher(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IEventProcessDispatcher, EventProcessDispatcher>();
        return services;
    }
}
