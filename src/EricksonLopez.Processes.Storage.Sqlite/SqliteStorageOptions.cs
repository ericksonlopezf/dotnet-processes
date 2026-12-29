// Copyright © Erickson Lopez. MIT License.
namespace EricksonLopez.Processes.Storage.Sqlite;

/// <summary>
/// Provides configuration and filesystem security validation options for <see cref="SqliteProcessStore{TState}"/>.
/// </summary>
public sealed class SqliteStorageOptions
{
    /// <summary>
    /// Gets or sets the SQLite connection string.
    /// </summary>
    /// <value>
    /// The SQLite connection string. The default value is <see cref="string.Empty"/>.
    /// </value>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the optional approved root directory within which file-based SQLite databases must reside.
    /// </summary>
    /// <value>
    /// The approved directory path, or <see langword="null"/> to restrict relative traversal paths to the current working directory.
    /// The default value is <see langword="null"/>.
    /// </value>
    public string? AllowedRootDirectory { get; set; }

    /// <summary>
    /// Gets or sets the table name for storing process instances.
    /// </summary>
    /// <value>
    /// The SQLite table name (supporting optional <c>schema.table</c> qualification). The default value is <c>ProcessInstances</c>.
    /// </value>
    public string TableName { get; set; } = "ProcessInstances";

    /// <summary>
    /// Validates and canonicalizes the configured connection string path.
    /// </summary>
    /// <returns>The canonicalized SQLite connection string.</returns>
    /// <exception cref="System.ArgumentNullException"><see cref="ConnectionString"/> is <see langword="null"/>.</exception>
    /// <exception cref="System.ArgumentException"><see cref="ConnectionString"/> is empty, white-space, contains null bytes, or is malformed.</exception>
    /// <exception cref="System.UnauthorizedAccessException">The resolved database path escapes <see cref="AllowedRootDirectory"/> or specifies a remote host authority.</exception>
    public string Validate() =>
        SqliteStorageSecurityValidator.SanitizeAndValidatePath(ConnectionString, AllowedRootDirectory);
}
