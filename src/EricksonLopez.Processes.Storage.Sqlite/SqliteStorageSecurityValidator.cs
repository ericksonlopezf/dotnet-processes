// Copyright © Erickson Lopez. MIT License.
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace EricksonLopez.Processes.Storage.Sqlite;

/// <summary>
/// Validates and canonicalizes SQLite file paths to prevent directory traversal (CWE-22).
/// </summary>
public static class SqliteStorageSecurityValidator
{
    /// <summary>
    /// Canonicalizes the <c>Data Source</c> path in a SQLite connection string and verifies that it does not traverse outside the allowed root directory.
    /// </summary>
    /// <param name="connectionString">The raw SQLite connection string.</param>
    /// <param name="allowedRootDirectory">The optional allowed base directory. When <see langword="null"/>, relative paths containing <c>..</c> are restricted to the current working directory.</param>
    /// <returns>The validated connection string with a canonicalized <c>Data Source</c> path.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connectionString"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty, white-space, contains null bytes, or is malformed.</exception>
    /// <exception cref="UnauthorizedAccessException">The resolved database file path escapes the allowed root directory or specifies a remote authority.</exception>
    public static string SanitizeAndValidatePath(string connectionString, string? allowedRootDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var builder = new SqliteConnectionStringBuilder(connectionString);
        var dataSource = builder.DataSource;
        if (string.IsNullOrWhiteSpace(dataSource) ||
            dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase) ||
            builder.Mode == SqliteOpenMode.Memory)
        {
            return connectionString;
        }

        var isFileUri = dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
        var rawPath = dataSource;
        string? uriQuery = null;

        if (isFileUri)
        {
            var uriBody = rawPath["file:".Length..];
            var queryIdx = uriBody.IndexOf('?', StringComparison.Ordinal);
            if (queryIdx >= 0)
            {
                uriQuery = uriBody[(queryIdx + 1)..];
                uriBody = uriBody[..queryIdx];
            }

            if (HasExactMemoryModeParameter(uriQuery))
            {
                return connectionString;
            }

            if (uriBody.StartsWith("//", StringComparison.Ordinal))
            {
                if (uriBody.StartsWith("///", StringComparison.Ordinal))
                {
                    uriBody = uriBody[2..];
                }
                else if (uriBody.StartsWith("//localhost/", StringComparison.OrdinalIgnoreCase))
                {
                    uriBody = uriBody["//localhost".Length..];
                }
                else
                {
                    throw new UnauthorizedAccessException("Remote host authorities in SQLite file URIs are prohibited.");
                }
            }

            rawPath = NormalizeWindowsUriDrivePath(UnescapeUriPath(uriBody), OperatingSystem.IsWindows());
        }

        if (rawPath.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("SQLite database path must not contain null bytes.", nameof(connectionString));
        }

        rawPath = rawPath.Replace('\\', Path.DirectorySeparatorChar);

        var hasTraversalSegments = rawPath.Contains("..", StringComparison.Ordinal);
        var effectiveRoot = !string.IsNullOrWhiteSpace(allowedRootDirectory)
            ? allowedRootDirectory
            : (hasTraversalSegments ? Directory.GetCurrentDirectory() : null);

        var canonicalRoot = effectiveRoot is not null ? Path.GetFullPath(effectiveRoot) : null;
        var canonicalPath = !Path.IsPathRooted(rawPath) && canonicalRoot is not null
            ? Path.GetFullPath(rawPath, canonicalRoot)
            : Path.GetFullPath(rawPath);

        if (canonicalRoot is not null)
        {
            var trimmedRoot = canonicalRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var rootWithSep = trimmedRoot + Path.DirectorySeparatorChar;
            var pathComparison = GetPathComparison(OperatingSystem.IsWindows());

            if (!canonicalPath.StartsWith(rootWithSep, pathComparison) &&
                !canonicalPath.Equals(trimmedRoot, pathComparison))
            {
                throw new UnauthorizedAccessException(
                    $"SQLite database path '{canonicalPath}' resolves outside allowed directory '{canonicalRoot}'.");
            }
        }

        if (!isFileUri)
        {
            builder.DataSource = canonicalPath;
            return builder.ConnectionString;
        }

        return connectionString;
    }

    internal static string NormalizeWindowsUriDrivePath(string rawPath, bool isWindows)
    {
        if (isWindows &&
            rawPath.Length >= 3 &&
            rawPath[0] == '/' &&
            char.IsAsciiLetter(rawPath[1]) &&
            rawPath[2] == ':')
        {
            return rawPath[1..];
        }

        return rawPath;
    }

    internal static StringComparison GetPathComparison(bool isWindows) =>
        isWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool HasExactMemoryModeParameter(string? uriQuery)
    {
        if (string.IsNullOrWhiteSpace(uriQuery))
        {
            return false;
        }

        var segments = uriQuery.Split('&', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            var unescaped = Uri.UnescapeDataString(segment);
            if (unescaped.Equals("mode=memory", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string UnescapeUriPath(string uriPath) =>
        Uri.UnescapeDataString(Uri.UnescapeDataString(uriPath));
}
