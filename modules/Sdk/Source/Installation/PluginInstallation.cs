namespace AIO.Sdk.Installation;

/// <summary>
/// Identifies a plugin to install, including its source and optional version or revision.
/// </summary>
/// <remarks>
/// Supported forms include <c>github:user/repository@main</c>, <c>git:https://github.com/user/repository.git@main</c>,
/// <c>nuget:Some.Plugin@1.2.0</c>, and <c>local:/absolute/path</c>. A fragment after <c>#</c> is interpreted as a
/// sub-directory inside the resolved source. Query values after <c>?</c> are exposed as <see cref="Options"/>.
/// </remarks>
/// <example>
/// <code>
/// var reference = PluginReference.Parse("nuget:Some.Plugin@1.2.0");
/// if (reference.Version == "1.2.0")
/// {
///     Console.WriteLine(reference.Identifier);
/// }
/// </code>
/// </example>
public sealed record PluginReference
{
    private PluginReference()
    {
    }

    /// <summary>
    /// Gets the normalized installation source type, such as <c>git</c>, <c>github</c>, <c>nuget</c>, or <c>local</c>.
    /// </summary>
    public string SourceType { get; init; } = "";

    /// <summary>
    /// Gets the source-specific identifier: a repository URL, a GitHub <c>owner/repository</c> pair, a package id, or a local path.
    /// </summary>
    public string Identifier { get; init; } = "";

    /// <summary>
    /// Gets the optional version, branch, tag, or commit requested from the source.
    /// </summary>
    public string? Version { get; init; }

    /// <summary>
    /// Gets the optional sub-directory inside the resolved source that contains the plugin.
    /// </summary>
    public string? Subpath { get; init; }

    /// <summary>
    /// Gets source options parsed from the query portion of the reference, if any.
    /// </summary>
    public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Gets the original reference text.
    /// </summary>
    public string Raw { get; init; } = "";

    /// <summary>
    /// Parses a plugin reference.
    /// </summary>
    /// <param name="value">The reference text to parse.</param>
    /// <returns>The parsed reference.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is empty or malformed.</exception>
    /// <example>
    /// <code>
    /// var git = PluginReference.Parse("github:acme/widgets@v1.2.0");
    /// var nuget = PluginReference.Parse("nuget:Acme.Widgets");
    /// </code>
    /// </example>
    public static PluginReference Parse(string value)
    {
        if (!TryParse(value, out var reference))
        {
            throw new ArgumentException($"Invalid plugin reference '{value}'.", nameof(value));
        }

        return reference;
    }

    /// <summary>
    /// Attempts to parse a plugin reference.
    /// </summary>
    /// <param name="value">The reference text to parse.</param>
    /// <param name="reference">The parsed reference when parsing succeeds.</param>
    /// <returns><see langword="true"/> when parsing succeeds; otherwise <see langword="false"/>.</returns>
    public static bool TryParse(string? value, out PluginReference reference)
    {
        reference = null!;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var raw = value.Trim();
        string working = raw;
        string? subpath = null;
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var fragmentIndex = working.IndexOf('#');
        if (fragmentIndex >= 0)
        {
            subpath = Uri.UnescapeDataString(working[(fragmentIndex + 1)..]).Trim('/');
            working = working[..fragmentIndex];
        }

        var queryIndex = working.IndexOf('?');
        if (queryIndex >= 0)
        {
            var query = working[(queryIndex + 1)..];
            working = working[..queryIndex];
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = pair.IndexOf('=');
                if (equals <= 0)
                {
                    return false;
                }

                options[Uri.UnescapeDataString(pair[..equals])] = Uri.UnescapeDataString(pair[(equals + 1)..]);
            }
        }

        string sourceType;
        string identifier;
        string? version = null;

        var prefixEnd = working.IndexOf(':');
        if (prefixEnd > 0 && IsSourcePrefix(working[..prefixEnd]))
        {
            sourceType = working[..prefixEnd].ToLowerInvariant();
            var rest = working[(prefixEnd + 1)..];
            if (string.IsNullOrWhiteSpace(rest))
            {
                return false;
            }

            switch (sourceType)
            {
                case "nuget":
                    SplitVersion(rest, '/', out identifier, out version);
                    break;
                case "github":
                    SplitVersion(rest, '/', out identifier, out version);
                    if (identifier.Split('/').Length != 2 || identifier.Split('/').Any(string.IsNullOrWhiteSpace))
                    {
                        return false;
                    }

                    break;
                case "git":
                    SplitGitVersion(rest, out identifier, out version);
                    break;
                case "local":
                case "file":
                    sourceType = "local";
                    identifier = Uri.UnescapeDataString(rest);
                    break;
                default:
                    // Future providers can introduce new source prefixes without changing this parser.
                    SplitVersion(rest, '/', out identifier, out version);
                    break;
            }
        }
        else if (working.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 working.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                 working.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase) ||
                 working.StartsWith("git@", StringComparison.OrdinalIgnoreCase))
        {
            sourceType = "git";
            SplitGitVersion(working, out identifier, out version);
        }
        else if (working.StartsWith("./", StringComparison.Ordinal) ||
                 working.StartsWith("../", StringComparison.Ordinal) ||
                 working.StartsWith("/", StringComparison.Ordinal) ||
                 working.StartsWith("~", StringComparison.Ordinal))
        {
            sourceType = "local";
            identifier = working;
        }
        else if (working.Contains('/', StringComparison.Ordinal))
        {
            sourceType = "github";
            SplitVersion(working, '/', out identifier, out version);
        }
        else
        {
            sourceType = "nuget";
            SplitVersion(working, '/', out identifier, out version);
        }

        identifier = identifier.Trim();
        if (identifier.Length == 0 || identifier.Any(char.IsWhiteSpace))
        {
            return false;
        }

        reference = new PluginReference
        {
            SourceType = sourceType,
            Identifier = identifier,
            Version = string.IsNullOrWhiteSpace(version) ? null : version.Trim(),
            Subpath = string.IsNullOrWhiteSpace(subpath) ? null : subpath,
            Options = options,
            Raw = raw
        };
        return true;
    }

    /// <summary>
    /// Creates a copy of this reference with additional or replacement options.
    /// </summary>
    /// <param name="additionalOptions">The options to merge into the copy.</param>
    /// <returns>A new reference with the merged options.</returns>
    public PluginReference WithOptions(IReadOnlyDictionary<string, string> additionalOptions)
    {
        var merged = new Dictionary<string, string>(Options, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in additionalOptions)
        {
            merged[key] = value;
        }

        return this with { Options = merged };
    }

    /// <inheritdoc />
    public override string ToString() => Raw;

    private static bool IsSourcePrefix(string prefix)
    {
        if (prefix.Length < 2 ||
            prefix.Equals("http", StringComparison.OrdinalIgnoreCase) ||
            prefix.Equals("https", StringComparison.OrdinalIgnoreCase) ||
            prefix.Equals("ssh", StringComparison.OrdinalIgnoreCase) ||
            prefix.Equals("ftp", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return prefix.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '+');
    }

    private static void SplitVersion(string rest, char separator, out string identifier, out string? version)
    {
        var at = rest.LastIndexOf('@');
        var firstSeparator = rest.IndexOf(separator);
        if (at > firstSeparator && at >= 0 && at < rest.Length - 1)
        {
            identifier = rest[..at];
            version = rest[(at + 1)..];
        }
        else
        {
            identifier = rest;
            version = null;
        }
    }

    private static void SplitGitVersion(string rest, out string identifier, out string? version)
    {
        var at = rest.LastIndexOf('@');
        if (at > 0 && at < rest.Length - 1)
        {
            var suffix = rest[(at + 1)..];
            var before = rest[..at];
            // Treat a trailing @ref as a revision when it follows .git or a repository path segment.
            if (before.EndsWith(".git", StringComparison.OrdinalIgnoreCase) || !suffix.Contains('/', StringComparison.Ordinal) && !suffix.Contains(':', StringComparison.Ordinal))
            {
                identifier = before;
                version = suffix;
                return;
            }
        }

        identifier = rest;
        version = null;
    }
}

/// <summary>
/// Represents a plugin package resolved from an installation source but not yet installed.
/// </summary>
/// <param name="PluginId">The plugin identifier declared by the package manifest.</param>
/// <param name="Version">The plugin version declared by the package manifest.</param>
/// <param name="SourceType">The installation source type that produced the package.</param>
/// <param name="SourceReference">The original plugin reference text.</param>
/// <param name="ArtifactDirectory">The directory containing the manifest and payload to install.</param>
/// <param name="ManifestPath">The full path to the plugin manifest, when known.</param>
/// <param name="TemporaryDirectory">A temporary directory owned by the provider that the coordinator must clean up.</param>
/// <param name="PackagePath">The downloaded package file path, when the source produced one.</param>
/// <example>
/// <code>
/// PluginPackage package = await source.ResolveAsync(reference, context, cancellationToken);
/// Console.WriteLine($"{package.PluginId} {package.Version}");
/// </code>
/// </example>
public sealed record PluginPackage(
    string PluginId,
    string Version,
    string SourceType,
    string SourceReference,
    string ArtifactDirectory,
    string? ManifestPath = null,
    string? TemporaryDirectory = null,
    string? PackagePath = null);

/// <summary>
/// Supplies installation options and targets to an <see cref="IPluginInstallationSource"/>.
/// </summary>
/// <remarks>
/// The coordinator sets <see cref="TargetDirectory"/> before calling
/// <see cref="IPluginInstallationSource.InstallAsync"/>; during resolution it is empty because the
/// plugin id and version are not known until the package manifest has been read.
/// </remarks>
/// <example>
/// <code>
/// var context = new PluginInstallationContext
/// {
///     ExtensionsDirectory = "~/.aiomcp/extensions",
///     Configuration = "Release",
///     SourceOptions = new Dictionary&lt;string, string&gt;()
/// };
/// </code>
/// </example>
public sealed class PluginInstallationContext
{
    /// <summary>
    /// Gets or sets the directory under which installed plugins are placed.
    /// </summary>
    public required string ExtensionsDirectory { get; init; }

    /// <summary>
    /// Gets or sets the exact target directory for this installation. Set by the coordinator before install.
    /// </summary>
    public string TargetDirectory { get; init; } = "";

    /// <summary>
    /// Gets or sets the build configuration used by sources that build plugins, such as <c>Debug</c> or <c>Release</c>.
    /// </summary>
    public string Configuration { get; init; } = "Release";

    /// <summary>
    /// Gets or sets whether declared permissions should be granted during installation.
    /// </summary>
    public bool GrantPermissions { get; init; }

    /// <summary>
    /// Gets or sets whether the plugin should be marked trusted during installation.
    /// </summary>
    public bool Trust { get; init; }

    /// <summary>
    /// Gets or sets source-specific options, such as additional NuGet feeds.
    /// </summary>
    public IReadOnlyDictionary<string, string> SourceOptions { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Defines a source from which plugins can be resolved and installed.
/// </summary>
/// <remarks>
/// Providers must not leave partially installed plugins behind when installation fails. They should
/// copy the complete validated payload into <see cref="PluginInstallationContext.TargetDirectory"/>
/// and throw on failure so the coordinator can roll back.
/// </remarks>
/// <example>
/// <code>
/// public sealed class ExampleSource : IPluginInstallationSource
/// {
///     public string SourceType =&gt; "example";
///     public Task&lt;PluginPackage&gt; ResolveAsync(PluginReference reference, PluginInstallationContext context, CancellationToken cancellationToken)
///         =&gt; throw new NotImplementedException();
///     public Task InstallAsync(PluginPackage package, PluginInstallationContext context, CancellationToken cancellationToken)
///         =&gt; throw new NotImplementedException();
/// }
/// </code>
/// </example>
public interface IPluginInstallationSource
{
    /// <summary>
    /// Gets the source type handled by this provider, matched case-insensitively against
    /// <see cref="PluginReference.SourceType"/>.
    /// </summary>
    string SourceType { get; }

    /// <summary>
    /// Resolves a reference to a plugin package without registering it.
    /// </summary>
    /// <param name="reference">The parsed plugin reference.</param>
    /// <param name="context">The installation context and source options.</param>
    /// <param name="cancellationToken">A token that cancels resolution.</param>
    /// <returns>The resolved package.</returns>
    Task<PluginPackage> ResolveAsync(
        PluginReference reference,
        PluginInstallationContext context,
        CancellationToken cancellationToken);

    /// <summary>
    /// Installs a resolved package into <see cref="PluginInstallationContext.TargetDirectory"/>.
    /// </summary>
    /// <param name="package">The resolved package.</param>
    /// <param name="context">The installation context, including the target directory.</param>
    /// <param name="cancellationToken">A token that cancels installation.</param>
    /// <returns>A task that completes when the payload has been copied.</returns>
    Task InstallAsync(
        PluginPackage package,
        PluginInstallationContext context,
        CancellationToken cancellationToken);
}

/// <summary>
/// Persistent metadata recorded for an installed plugin.
/// </summary>
/// <param name="PluginId">The unique plugin identifier.</param>
/// <param name="Version">The installed plugin version.</param>
/// <param name="SourceType">The source type that installed the plugin.</param>
/// <param name="SourceReference">The original plugin reference text.</param>
/// <param name="InstallationDirectory">The directory containing the installed manifest and assemblies.</param>
/// <param name="ManifestPath">The full path to the installed manifest.</param>
/// <param name="InstalledAt">The time the plugin was installed.</param>
/// <example>
/// <code>
/// InstalledPluginRecord record = new(
///     "acme.text-tools", "1.0.0", "local", "local:./build",
///     "~/.aiomcp/extensions/acme.text-tools/1.0.0",
///     "~/.aiomcp/extensions/acme.text-tools/1.0.0/aio.plugin.json",
///     DateTimeOffset.UtcNow);
/// </code>
/// </example>
public sealed record InstalledPluginRecord(
    string PluginId,
    string Version,
    string SourceType,
    string SourceReference,
    string InstallationDirectory,
    string? ManifestPath,
    DateTimeOffset InstalledAt);

/// <summary>
/// Stores persistent metadata for installed plugins.
/// </summary>
public interface IPluginRegistry
{
    /// <summary>
    /// Lists all installed plugins.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>The installed plugin records.</returns>
    Task<IReadOnlyList<InstalledPluginRecord>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the record for one plugin, if installed.
    /// </summary>
    /// <param name="pluginId">The plugin identifier.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>The record, or <see langword="null"/> when the plugin is not installed.</returns>
    Task<InstalledPluginRecord?> GetAsync(string pluginId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Registers or replaces the record for a plugin.
    /// </summary>
    /// <param name="record">The record to store.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>A task that completes when the record has been persisted.</returns>
    Task RegisterAsync(InstalledPluginRecord record, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the record for a plugin.
    /// </summary>
    /// <param name="pluginId">The plugin identifier.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns><see langword="true"/> when a record was removed.</returns>
    Task<bool> RemoveAsync(string pluginId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Options used by <see cref="IPluginInstallationCoordinator"/>.
/// </summary>
public sealed class PluginInstallationOptions
{
    /// <summary>
    /// Gets or sets the directory under which plugins are installed, such as <c>~/.aiomcp/extensions</c>.
    /// </summary>
    public required string ExtensionsDirectory { get; init; }

    /// <summary>
    /// Gets or sets the AIO MCP home directory used for permission and trust configuration.
    /// </summary>
    /// <remarks>
    /// When not set, the coordinator derives it as the parent of <see cref="ExtensionsDirectory"/>.
    /// </remarks>
    public string? HomeDirectory { get; init; }

    /// <summary>
    /// Gets or sets the build configuration used by providers that build plugins.
    /// </summary>
    public string Configuration { get; init; } = "Release";

    /// <summary>
    /// Gets or sets whether declared permissions should be granted to newly installed plugins.
    /// </summary>
    public bool GrantPermissions { get; init; }

    /// <summary>
    /// Gets or sets whether newly installed plugins should be marked trusted.
    /// </summary>
    public bool Trust { get; init; }

    /// <summary>
    /// Gets or sets whether an existing installation of the same plugin may be replaced.
    /// </summary>
    public bool Update { get; init; }

    /// <summary>
    /// Gets or sets source-specific options shared with providers.
    /// </summary>
    public IReadOnlyDictionary<string, string> SourceOptions { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Creates a copy of these options with update semantics enabled.
    /// </summary>
    /// <returns>A new options instance with <see cref="Update"/> set to <see langword="true"/>.</returns>
    public PluginInstallationOptions AsUpdate() => new()
    {
        ExtensionsDirectory = ExtensionsDirectory,
        HomeDirectory = HomeDirectory,
        Configuration = Configuration,
        GrantPermissions = GrantPermissions,
        Trust = Trust,
        Update = true,
        SourceOptions = SourceOptions
    };
}

/// <summary>
/// Outcome of an installation operation coordinated through <see cref="IPluginInstallationCoordinator"/>.
/// </summary>
/// <param name="Success">Whether the operation succeeded.</param>
/// <param name="Record">The installed plugin record when installation succeeds.</param>
/// <param name="Error">A human-readable error when installation fails.</param>
/// <param name="ErrorCode">A machine-readable error code when installation fails.</param>
/// <param name="Warnings">Non-fatal warnings produced during installation.</param>
public sealed record PluginInstallationResult(
    bool Success,
    InstalledPluginRecord? Record,
    string? Error,
    string? ErrorCode,
    IReadOnlyList<string> Warnings)
{
    /// <summary>
    /// Creates a successful result.
    /// </summary>
    /// <param name="record">The installed plugin record.</param>
    /// <param name="warnings">Optional non-fatal warnings.</param>
    /// <returns>The successful result.</returns>
    public static PluginInstallationResult Ok(
        InstalledPluginRecord record,
        IReadOnlyList<string>? warnings = null)
    {
        return new PluginInstallationResult(true, record, null, null, warnings ?? []);
    }

    /// <summary>
    /// Creates a failed result.
    /// </summary>
    /// <param name="error">A human-readable error.</param>
    /// <param name="errorCode">A machine-readable error code.</param>
    /// <returns>The failed result.</returns>
    public static PluginInstallationResult Fail(string error, string errorCode)
    {
        return new PluginInstallationResult(false, null, error, errorCode, []);
    }
}

/// <summary>
/// Coordinates plugin installation through <see cref="IPluginInstallationSource"/> providers and an
/// <see cref="IPluginRegistry"/>.
/// </summary>
/// <remarks>
/// The coordinator owns reference parsing, provider selection, duplicate detection, validation,
/// registration and rollback. Providers own source-specific acquisition and build behaviour; the
/// coordinator must not contain Git- or NuGet-specific logic.
/// </remarks>
/// <example>
/// <code>
/// var result = await coordinator.InstallAsync(
///     PluginReference.Parse("nuget:Acme.Plugin@1.0.0"),
///     new PluginInstallationOptions { ExtensionsDirectory = extensionsPath },
///     cancellationToken);
/// </code>
/// </example>
public interface IPluginInstallationCoordinator
{
    /// <summary>
    /// Installs a plugin from a reference.
    /// </summary>
    /// <param name="reference">The parsed plugin reference.</param>
    /// <param name="options">Installation options.</param>
    /// <param name="cancellationToken">A token that cancels installation.</param>
    /// <returns>The installation outcome.</returns>
    Task<PluginInstallationResult> InstallAsync(
        PluginReference reference,
        PluginInstallationOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Installs or replaces a plugin from a reference.
    /// </summary>
    /// <param name="reference">The parsed plugin reference.</param>
    /// <param name="options">Installation options.</param>
    /// <param name="cancellationToken">A token that cancels the update.</param>
    /// <returns>The installation outcome.</returns>
    Task<PluginInstallationResult> UpdateAsync(
        PluginReference reference,
        PluginInstallationOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes an installed plugin and its registry record.
    /// </summary>
    /// <param name="pluginId">The plugin identifier.</param>
    /// <param name="options">Options identifying the extensions directory.</param>
    /// <param name="cancellationToken">A token that cancels removal.</param>
    /// <returns>The removal outcome.</returns>
    Task<PluginInstallationResult> RemoveAsync(
        string pluginId,
        PluginInstallationOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists installed plugins known to the registry.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>The installed plugin records.</returns>
    Task<IReadOnlyList<InstalledPluginRecord>> ListAsync(CancellationToken cancellationToken = default);
}
