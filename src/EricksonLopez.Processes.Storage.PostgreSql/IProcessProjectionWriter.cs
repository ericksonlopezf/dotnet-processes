// Copyright © Erickson Lopez. MIT License.
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes.Abstractions;
using Npgsql;

namespace EricksonLopez.Processes.Storage.PostgreSql;

/// <summary>
/// Projects persisted process state into relational PostgreSQL tables or columns within the same database transaction as <see cref="PostgreSqlProcessStore{TState}"/>.
/// </summary>
/// <typeparam name="TState">The process domain state type.</typeparam>
public interface IProcessProjectionWriter<TState>
    where TState : notnull
{
    /// <summary>
    /// Writes relational projections for the persisted <paramref name="instance"/> using the active PostgreSQL connection and transaction.
    /// </summary>
    /// <param name="instance">The persisted process instance.</param>
    /// <param name="connection">The open PostgreSQL connection participating in the persistence transaction.</param>
    /// <param name="transaction">The active PostgreSQL transaction shared with process state persistence.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) projection operation.</returns>
    ValueTask ProjectAsync(
        ProcessInstance<TState> instance,
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken = default);
}
