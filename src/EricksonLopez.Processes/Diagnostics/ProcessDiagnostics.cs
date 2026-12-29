// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.RegularExpressions;

namespace EricksonLopez.Processes;

/// <summary>
/// Provides standard observability instruments for process execution and tracing.
/// </summary>
public static partial class ProcessDiagnostics
{
    /// <summary>
    /// Represents the diagnostic telemetry source name.
    /// </summary>
    public const string SourceName = "EricksonLopez.Processes";

    /// <summary>
    /// Represents the canonical instrumentation version for OpenTelemetry sources and meters.
    /// </summary>
    public const string InstrumentationVersion = "3.0.0";

    /// <summary>
    /// Represents the <see cref="ActivitySource"/> that traces process lifecycles, state transitions, and compensations.
    /// </summary>
    public static readonly ActivitySource ActivitySource = new(SourceName, InstrumentationVersion);

    /// <summary>
    /// Represents the <see cref="Meter"/> that emits process execution metrics.
    /// </summary>
    public static readonly Meter Meter = new(SourceName, InstrumentationVersion);

    private const string CountUnit = "count";
    private const string ProcessTypeTag = "process.type";
    private const string ProcessVersionTag = "process.version";

    private static readonly Counter<long> ProcessesStartedCounter =
        Meter.CreateCounter<long>("processes.started", CountUnit, "Total number of processes started");

    private static readonly Counter<long> ProcessesCompletedCounter =
        Meter.CreateCounter<long>("processes.completed", CountUnit, "Total number of processes successfully completed");

    private static readonly Counter<long> ProcessesFailedCounter =
        Meter.CreateCounter<long>("processes.failed", CountUnit, "Total number of processes that failed");

    private static readonly Counter<long> ProcessesCompensatedCounter =
        Meter.CreateCounter<long>("processes.compensated", CountUnit, "Total number of sagas successfully compensated");

    private static readonly Counter<long> ConcurrencyConflictsCounter =
        Meter.CreateCounter<long>("processes.concurrency_conflicts", CountUnit, "Total number of optimistic concurrency conflicts");

    private static readonly Histogram<double> TransitionDurationHistogram =
        Meter.CreateHistogram<double>("processes.transition.duration", "ms", "Duration of process state transitions in milliseconds");

    /// <summary>
    /// Records a metric event indicating that a process instance was started.
    /// </summary>
    /// <param name="processType">The logical process type name.</param>
    /// <param name="version">The schema or definition version number.</param>
    public static void RecordProcessStarted(string processType, int version)
    {
        var tags = new TagList
        {
            { ProcessTypeTag, processType },
            { ProcessVersionTag, version }
        };
        ProcessesStartedCounter.Add(1, tags);
    }

    /// <summary>
    /// Records a metric event indicating that a process instance completed successfully.
    /// </summary>
    /// <param name="processType">The logical process type name.</param>
    /// <param name="version">The schema or definition version number.</param>
    public static void RecordProcessCompleted(string processType, int version)
    {
        var tags = new TagList
        {
            { ProcessTypeTag, processType },
            { ProcessVersionTag, version }
        };
        ProcessesCompletedCounter.Add(1, tags);
    }

    /// <summary>
    /// Records a metric event indicating that a process instance failed, using a bounded failure category to prevent secret leakage and metric cardinality explosion.
    /// </summary>
    /// <param name="processType">The logical process type name.</param>
    /// <param name="version">The schema or definition version number.</param>
    /// <param name="reason">The optional failure reason explanation (classified into a bounded category for metrics and scrubbed for active trace events).</param>
    public static void RecordProcessFailed(string processType, int version, string? reason)
    {
        var category = ClassifyFailureReason(reason);
        RecordProcessFailed(processType, version, category);

        var activity = Activity.Current;
        if (activity is not null)
        {
            var categoryText = category.ToString();
            activity.SetTag("error.type", categoryText);
            var scrubbedReason = !string.IsNullOrWhiteSpace(reason) ? ScrubSensitiveData(reason) : categoryText;
            activity.SetStatus(ActivityStatusCode.Error, scrubbedReason);

            if (!string.IsNullOrWhiteSpace(reason))
            {
                activity.AddEvent(new ActivityEvent(
                    "ProcessFailed",
                    tags: new ActivityTagsCollection
                    {
                        { "error.category", categoryText },
                        { "error.message", scrubbedReason }
                    }));
            }
        }
    }

    /// <summary>
    /// Records a metric event indicating that a process instance failed with an explicit bounded <see cref="ProcessFailureCategory"/>.
    /// </summary>
    /// <param name="processType">The logical process type name.</param>
    /// <param name="version">The schema or definition version number.</param>
    /// <param name="category">The bounded failure category.</param>
    public static void RecordProcessFailed(string processType, int version, ProcessFailureCategory category)
    {
        var categoryName = category.ToString();
        var tags = new TagList
        {
            { ProcessTypeTag, processType },
            { ProcessVersionTag, version },
            { "error.category", categoryName },
            { "error.type", categoryName }
        };
        ProcessesFailedCounter.Add(1, tags);
    }

    /// <summary>
    /// Classifies an arbitrary failure reason string into a strictly bounded <see cref="ProcessFailureCategory"/>.
    /// </summary>
    /// <param name="reason">The raw failure reason string.</param>
    /// <returns>A bounded <see cref="ProcessFailureCategory"/> value.</returns>
    public static ProcessFailureCategory ClassifyFailureReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return ProcessFailureCategory.Unknown;
        }

        if (reason.Contains("compensat", StringComparison.OrdinalIgnoreCase))
        {
            return ProcessFailureCategory.CompensationFailure;
        }

        if (reason.Contains("concurrency", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("conflict", StringComparison.OrdinalIgnoreCase))
        {
            return ProcessFailureCategory.ConcurrencyConflict;
        }

        if (reason.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("timed out", StringComparison.OrdinalIgnoreCase))
        {
            return ProcessFailureCategory.Timeout;
        }

        if (reason.Contains("database", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("sql", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("connection", StringComparison.OrdinalIgnoreCase))
        {
            return ProcessFailureCategory.Database;
        }

        if (reason.Contains("validat", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("invalid", StringComparison.OrdinalIgnoreCase))
        {
            return ProcessFailureCategory.ValidationFailure;
        }

        if (reason.Contains("transient", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("unavailable", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("network", StringComparison.OrdinalIgnoreCase))
        {
            return ProcessFailureCategory.TransientFault;
        }

        return ProcessFailureCategory.BusinessRuleViolation;
    }

    /// <summary>
    /// Scrubs potential credentials, passwords, URI userinfo, authorization headers, or JSON secrets from a diagnostic string before recording to trace spans.
    /// </summary>
    /// <param name="input">The raw diagnostic message.</param>
    /// <returns>A scrubbed message with sensitive material redacted.</returns>
    public static string ScrubSensitiveData(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var scrubbed = SensitiveKeyValueRegex().Replace(input, "$1=[REDACTED]");
        scrubbed = SensitiveUriCredentialsRegex().Replace(scrubbed, "$1[REDACTED]$3");
        scrubbed = SensitiveAuthHeaderRegex().Replace(scrubbed, "$1 [REDACTED]");
        scrubbed = SensitiveJsonSecretRegex().Replace(scrubbed, "$1\"[REDACTED]\"");
        return scrubbed;
    }

    [GeneratedRegex(@"(password|pwd|secret|token|apikey|api[_-]?key|accountkey|sharedaccesskey|access[_-]?key|client[_-]?secret)\s*=\s*(?:""[^""]*""|'[^']*'|[^;\s""']+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveKeyValueRegex();

    [GeneratedRegex(@"([a-zA-Z][a-zA-Z0-9+.-]*://[^/\s:@]+:)([^@\s/]+)(@)", RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveUriCredentialsRegex();

    [GeneratedRegex(@"\b(Bearer|Basic)\s+([A-Za-z0-9\-._~+/]+=*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveAuthHeaderRegex();

    [GeneratedRegex(@"(""(?:password|pwd|secret|token|apikey|api_key|accountkey|sharedaccesskey|accesskey|access_key|clientsecret|client_secret)""\s*:\s*)""[^""]*""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveJsonSecretRegex();

    /// <summary>
    /// Records a metric event indicating that a saga successfully completed compensation.
    /// </summary>
    /// <param name="processType">The logical process type name.</param>
    /// <param name="version">The schema or definition version number.</param>
    public static void RecordProcessCompensated(string processType, int version)
    {
        var tags = new TagList
        {
            { ProcessTypeTag, processType },
            { ProcessVersionTag, version }
        };
        ProcessesCompensatedCounter.Add(1, tags);
    }

    /// <summary>
    /// Records a metric event indicating an optimistic concurrency conflict during state persistence.
    /// </summary>
    /// <param name="processType">The logical process type name.</param>
    /// <param name="version">The schema or definition version number.</param>
    public static void RecordConcurrencyConflict(string processType, int version)
    {
        var tags = new TagList
        {
            { ProcessTypeTag, processType },
            { ProcessVersionTag, version }
        };
        ConcurrencyConflictsCounter.Add(1, tags);
    }

    /// <summary>
    /// Records the execution duration of a process state transition.
    /// </summary>
    /// <param name="processType">The logical process type name.</param>
    /// <param name="durationMs">The elapsed duration in milliseconds.</param>
    public static void RecordTransitionDuration(string processType, double durationMs)
    {
        var tags = new TagList
        {
            { ProcessTypeTag, processType }
        };
        TransitionDurationHistogram.Record(durationMs, tags);
    }
}
