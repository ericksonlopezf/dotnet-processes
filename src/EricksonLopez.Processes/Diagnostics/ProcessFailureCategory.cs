// Copyright © Erickson Lopez. MIT License.

namespace EricksonLopez.Processes;

/// <summary>
/// Defines strictly bounded failure categories for OpenTelemetry metric dimensions to prevent cardinality explosion and credential leakage.
/// </summary>
public enum ProcessFailureCategory
{
    /// <summary>
    /// Indicates that the failure category is unknown or unspecified.
    /// </summary>
    Unknown = 0,

    /// <summary>
    /// Indicates that a transient infrastructure or network fault occurred.
    /// </summary>
    TransientFault = 1,

    /// <summary>
    /// Indicates that a domain business rule rejected the state transition.
    /// </summary>
    BusinessRuleViolation = 2,

    /// <summary>
    /// Indicates that input or state validation failed.
    /// </summary>
    ValidationFailure = 3,

    /// <summary>
    /// Indicates that optimistic concurrency retries were exhausted.
    /// </summary>
    ConcurrencyConflict = 4,

    /// <summary>
    /// Indicates that an operation timed out.
    /// </summary>
    Timeout = 5,

    /// <summary>
    /// Indicates that a saga compensation step failed during rollback.
    /// </summary>
    CompensationFailure = 6,

    /// <summary>
    /// Indicates that a database or connection failure occurred.
    /// </summary>
    Database = 7
}
