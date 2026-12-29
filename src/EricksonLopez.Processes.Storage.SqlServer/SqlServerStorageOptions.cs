// Copyright © Erickson Lopez. MIT License.
using System;
using System.Runtime.InteropServices;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace EricksonLopez.Processes.Storage.SqlServer;

/// <summary>
/// Provides configuration and cross-platform TLS diagnostic options for <see cref="SqlServerProcessStore{TState}"/>.
/// </summary>
public sealed class SqlServerStorageOptions
{
    private static readonly Action<ILogger, string, Exception?> LogCrossPlatformTlsWarning =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(1848, nameof(ValidateCrossPlatformTlsConfiguration)),
            "SQL Server connection is configured with Encrypt=True and TrustServerCertificate=False on non-Windows platform ({OSDescription}). Ensure the SQL Server TLS certificate chains to a trusted root CA in the host OpenSSL trust store, or set TrustServerCertificate=True for local/containerized environments.");

    /// <summary>
    /// Gets or sets the SQL Server connection string.
    /// </summary>
    /// <value>
    /// The SQL Server connection string. The default value is <see cref="string.Empty"/>.
    /// </value>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the table name for process instances (supports schema qualification such as <c>dbo.ProcessInstances</c>).
    /// </summary>
    /// <value>
    /// The SQL Server table identifier. The default value is <c>ProcessInstances</c>.
    /// </value>
    public string TableName { get; set; } = "ProcessInstances";

    /// <summary>
    /// Inspects the SQL Server connection string and emits a diagnostic warning if running on non-Windows with <c>Encrypt=True</c> and <c>TrustServerCertificate=False</c>, where managed SNI and OpenSSL 3.0 may reject self-signed or container SQL Server certificates.
    /// </summary>
    /// <param name="connectionString">The SQL Server connection string to inspect.</param>
    /// <param name="logger">The logger used to emit diagnostic warnings.</param>
    /// <param name="simulateNonWindows">Optional flag for testing non-Windows TLS diagnostics on Windows hosts.</param>
    /// <returns><see langword="true"/> if a potential cross-platform SNI TLS certificate warning was emitted; otherwise, <see langword="false"/>.</returns>
    public static bool ValidateCrossPlatformTlsConfiguration(
        string connectionString,
        ILogger? logger,
        bool simulateNonWindows = false)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return false;
        }

        try
        {
            var builder = new SqlConnectionStringBuilder(connectionString);
            var isNonWindows = !OperatingSystem.IsWindows() || simulateNonWindows;
            if (isNonWindows && builder.Encrypt && !builder.TrustServerCertificate)
            {
                if (logger is not null)
                {
                    LogCrossPlatformTlsWarning(logger, RuntimeInformation.OSDescription, null);
                }

                return true;
            }
        }
        catch (ArgumentException)
        {
            // Ignore malformed test connection strings so table validation tests execute normally.
        }

        return false;
    }
}
