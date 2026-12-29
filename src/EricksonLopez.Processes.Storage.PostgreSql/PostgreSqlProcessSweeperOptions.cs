// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using EricksonLopez.Processes.Abstractions;

namespace EricksonLopez.Processes.Storage.PostgreSql;

/// <summary>
/// Configures the <see cref="PostgreSqlProcessSweeper{TState}"/> for advisory-lock coordinated recovery of stale or timed-out process instances.
/// </summary>
public sealed class PostgreSqlProcessSweeperOptions
{
    private static readonly ProcessStatus[] DefaultTargetStatuses =
    [
        ProcessStatus.Initialized,
        ProcessStatus.Running,
        ProcessStatus.Suspended,
        ProcessStatus.Compensating
    ];

    private string _tableName = "process_instances";
    private TimeSpan _staleThreshold = TimeSpan.FromMinutes(5);
    private TimeSpan _sweepInterval = TimeSpan.FromSeconds(30);
    private int _batchSize = 100;
    private IReadOnlyList<ProcessStatus> _targetStatuses = DefaultTargetStatuses;

    /// <summary>
    /// Gets or sets the PostgreSQL table name containing process instances.
    /// </summary>
    /// <value>
    /// A validated SQL identifier (optionally <c>schema.table</c> qualified). The default value is <c>process_instances</c>.
    /// </value>
    /// <exception cref="ArgumentNullException">The assigned value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The assigned value is not a valid SQL identifier.</exception>
    public string TableName
    {
        get => _tableName;
        set
        {
            _ = PostgreSqlProcessSchema.ValidateAndQuoteTableName(value);
            _tableName = value;
        }
    }

    /// <summary>
    /// Gets or sets the inactivity duration after <c>updated_at</c> before a non-terminal process instance is considered stale.
    /// </summary>
    /// <value>
    /// A strictly positive <see cref="TimeSpan"/> duration. The default value is <c>5</c> minutes (<c>TimeSpan.FromMinutes(5)</c>).
    /// </value>
    /// <exception cref="ArgumentOutOfRangeException">The assigned duration is less than or equal to <see cref="TimeSpan.Zero"/>.</exception>
    public TimeSpan StaleThreshold
    {
        get => _staleThreshold;
        set
        {
            if (value <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "StaleThreshold must be strictly greater than zero.");
            }

            _staleThreshold = value;
        }
    }

    /// <summary>
    /// Gets or sets the interval between sweep cycles when running continuously via <see cref="PostgreSqlProcessSweeper{TState}.RunAsync"/>.
    /// </summary>
    /// <value>
    /// A strictly positive <see cref="TimeSpan"/> interval. The default value is <c>30</c> seconds (<c>TimeSpan.FromSeconds(30)</c>).
    /// </value>
    /// <exception cref="ArgumentOutOfRangeException">The assigned duration is less than or equal to <see cref="TimeSpan.Zero"/>.</exception>
    public TimeSpan SweepInterval
    {
        get => _sweepInterval;
        set
        {
            if (value <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "SweepInterval must be strictly greater than zero.");
            }

            _sweepInterval = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum number of stale process instances retrieved per sweep cycle.
    /// </summary>
    /// <value>
    /// An integer batch size in the inclusive range <c>1</c> to <c>10000</c> instances. The default value is <c>100</c>.
    /// </value>
    /// <exception cref="ArgumentOutOfRangeException">The assigned value is outside the range <c>1</c>..<c>10000</c>.</exception>
    public int BatchSize
    {
        get => _batchSize;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 10000);
            _batchSize = value;
        }
    }

    /// <summary>
    /// Gets or sets an optional explicit 64-bit PostgreSQL advisory lock key for <c>pg_try_advisory_xact_lock</c>.
    /// </summary>
    /// <value>
    /// An explicit 64-bit lock key, or <see langword="null"/> to compute a deterministic SHA-256 derived key from
    /// <see cref="TableName"/>. The default value is <see langword="null"/>.
    /// </value>
    public long? AdvisoryLockKey { get; set; }

    /// <summary>
    /// Gets or sets the process statuses scanned during sweep cycles.
    /// </summary>
    /// <value>
    /// A non-empty list of non-terminal <see cref="ProcessStatus"/> values. The default value contains
    /// <see cref="ProcessStatus.Initialized"/>, <see cref="ProcessStatus.Running"/>,
    /// <see cref="ProcessStatus.Suspended"/>, and <see cref="ProcessStatus.Compensating"/>.
    /// </value>
    /// <exception cref="ArgumentNullException">The assigned list is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The assigned list is empty or contains a terminal/undefined status.</exception>
    public IReadOnlyList<ProcessStatus> TargetStatuses
    {
        get => _targetStatuses;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Count == 0)
            {
                throw new ArgumentException("TargetStatuses must contain at least one non-terminal ProcessStatus.", nameof(value));
            }

            foreach (var status in value)
            {
                if (status is not (ProcessStatus.Initialized or ProcessStatus.Running or ProcessStatus.Suspended or ProcessStatus.Compensating))
                {
                    throw new ArgumentException($"TargetStatuses cannot contain terminal or undefined status '{status}'.", nameof(value));
                }
            }

            _targetStatuses = value;
        }
    }
}
