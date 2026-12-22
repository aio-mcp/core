using System.Text;
using AIO.Sdk;

namespace AIO.Core.Logging
{
    /// <summary>
    /// Defines the severity levels supported by the runtime logger.
    /// </summary>
    /// <remarks>
    /// Values increase with severity so comparisons can filter low-severity messages.
    /// <see cref="Warning"/> is an alias for <see cref="Warn"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// var level = AioLogger.ParseLevel("warning"); // AioLogLevel.Warn
    /// </code>
    /// </example>
    public enum AioLogLevel
    {
        /// <summary>
        /// Diagnostic detail useful during development and troubleshooting.
        /// </summary>
        Debug = 0,

        /// <summary>
        /// General informational messages about normal operation.
        /// </summary>
        Info = 1,

        /// <summary>
        /// Potentially harmful situations that do not prevent operation.
        /// </summary>
        Warn = 2,

        /// <summary>
        /// Alias for <see cref="Warn"/> retained for configuration compatibility.
        /// </summary>
        Warning = Warn,

        /// <summary>
        /// Failures that require attention.
        /// </summary>
        Error = 3
    }

    /// <summary>
    /// Thread-safe file and stderr logger. stdout is never written to because it is reserved for MCP.
    /// </summary>
    /// <remarks>
    /// All writes are serialized through a private lock object. File I/O and stderr failures
    /// are swallowed so logging cannot terminate the runtime. Errors are always mirrored to
    /// stderr in addition to the optional file sink.
    /// </remarks>
    /// <example>
    /// <code>
    /// var logger = AioLogger.Create(storage, "info");
    /// logger.Log(AioLogLevel.Warn, "Configuration fallback applied.");
    /// logger.Dispose();
    /// </code>
    /// </example>
    public sealed class AioLogger : IDisposable
    {
        /// <summary>
        /// Synchronization object guarding the level and all writer access.
        /// </summary>
        private readonly object _gate = new();

        /// <summary>
        /// The optional file writer; <see langword="null"/> when no log path was configured.
        /// </summary>
        private readonly StreamWriter? _writer;

        /// <summary>
        /// Indicates whether every accepted message is also written to stderr.
        /// </summary>
        private readonly bool _mirrorToStderr;

        /// <summary>
        /// The minimum level required for a message to be emitted.
        /// </summary>
        private AioLogLevel _minimumLevel;

        /// <summary>
        /// Initializes a logger with an optional file path, minimum level and stderr mirroring.
        /// </summary>
        /// <param name="logFilePath">The log file path to append to, or <see langword="null"/>/blank for file-less logging.</param>
        /// <param name="minimumLevel">The minimum level name; unrecognized values fall back to <c>info</c>.</param>
        /// <param name="mirrorToStderr"><see langword="true"/> to copy all accepted messages to stderr.</param>
        /// <remarks>
        /// The file is opened for append with shared read/write access so log files can be
        /// tailed while the runtime is active, and UTF-8 output is written without a BOM.
        /// </remarks>
        /// <exception cref="IOException">Thrown when the log file or its directory cannot be opened.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when the log file cannot be written.</exception>
        /// <example>
        /// <code>
        /// using var logger = new AioLogger("/tmp/aio.log", "debug");
        /// using var pluginLogger = logger.ForPlugin("demo.plugin");
        /// pluginLogger.Info("Plugin started.");
        /// </code>
        /// </example>
        public AioLogger(string? logFilePath, string minimumLevel = "info", bool mirrorToStderr = false)
        {
            _mirrorToStderr = mirrorToStderr;
            _minimumLevel = ParseLevel(minimumLevel);

            // Only open a file sink when a path was supplied.
            if (!string.IsNullOrWhiteSpace(logFilePath))
            {
                // Ensure the parent directory exists before opening the file stream.
                var directory = Path.GetDirectoryName(logFilePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                // Append mode with shared access and immediate flush for durable, tail-able logs.
                var stream = new FileStream(logFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                {
                    AutoFlush = true
                };
            }
        }

        /// <summary>
        /// Gets the log file path recorded when the logger is created through <see cref="Create"/>.
        /// </summary>
        /// <value>The configured log file path, or <see langword="null"/> when unknown.</value>
        public string? LogFilePath { get; private init; }

        /// <summary>
        /// Updates the minimum level at runtime.
        /// </summary>
        /// <param name="level">The new minimum level name; unrecognized values fall back to <c>info</c>.</param>
        /// <remarks>
        /// The change is applied under the logger lock so concurrent logging observes a
        /// consistent level.
        /// </remarks>
        /// <example>
        /// <code>
        /// logger.SetLevel("debug");
        /// </code>
        /// </example>
        public void SetLevel(string level)
        {
            // Serialize the level update with concurrent log calls.
            lock (_gate)
            {
                _minimumLevel = ParseLevel(level);
            }
        }

        /// <summary>
        /// Creates a logger bound to a global storage layout's log file.
        /// </summary>
        /// <param name="storage">The storage layout providing the log file path.</param>
        /// <param name="minimumLevel">The minimum level name; defaults to <c>info</c>.</param>
        /// <returns>A logger configured with <see cref="LogFilePath"/> set to the storage log path.</returns>
        /// <exception cref="IOException">Thrown when the log file cannot be opened.</exception>
        /// <example>
        /// <code>
        /// var logger = AioLogger.Create(storage, "warn");
        /// </code>
        /// </example>
        public static AioLogger Create(Configuration.GlobalStorage storage, string minimumLevel = "info")
        {
            return new AioLogger(storage.LogFilePath, minimumLevel)
            {
                LogFilePath = storage.LogFilePath
            };
        }

        /// <summary>
        /// Writes a structured log line when the message meets the minimum level.
        /// </summary>
        /// <param name="level">The severity of the message.</param>
        /// <param name="message">The message text; line endings are collapsed to spaces.</param>
        /// <param name="exception">An optional exception whose type and message are appended.</param>
        /// <param name="pluginId">An optional plugin identifier included as a tag.</param>
        /// <param name="executionId">An optional execution identifier included as a tag.</param>
        /// <remarks>
        /// Lines are formatted as an ISO-8601 UTC timestamp, level, optional tags and message.
        /// The entire operation is protected by <c>_gate</c> to keep lines from interleaving.
        /// Sink failures are ignored and messages at or above <see cref="AioLogLevel.Error"/>
        /// are always mirrored to stderr.
        /// </remarks>
        /// <example>
        /// <code>
        /// logger.Log(AioLogLevel.Info, "Plugin loaded.", pluginId: "acme.tools");
        /// </code>
        /// </example>
        public void Log(AioLogLevel level, string message, Exception? exception = null, string? pluginId = null, string? executionId = null)
        {
            // Serialize filtering, formatting and both sinks under one lock.
            lock (_gate)
            {
                // Drop messages below the configured threshold.
                if (level < _minimumLevel)
                {
                    return;
                }

                // Build the full line before writing so sinks receive identical output.
                var builder = new StringBuilder();
                builder.Append(DateTimeOffset.UtcNow.ToString("O"));
                builder.Append(" [").Append(level.ToString().ToUpperInvariant()).Append(']');
                if (!string.IsNullOrWhiteSpace(pluginId))
                {
                    builder.Append(" [plugin:").Append(pluginId).Append(']');
                }

                if (!string.IsNullOrWhiteSpace(executionId))
                {
                    builder.Append(" [exec:").Append(executionId).Append(']');
                }

                // Collapse line breaks so each entry remains a single log line.
                builder.Append(' ').Append(message.ReplaceLineEndings(" "));
                if (exception is not null)
                {
                    builder.Append(" | ").Append(exception.GetType().Name).Append(": ")
                        .Append(exception.Message.ReplaceLineEndings(" "));
                }

                var line = builder.ToString();
                try
                {
                    // File sink is optional; failures must not escape the logger.
                    _writer?.WriteLine(line);
                }
                catch
                {
                    // Logging must never bring down the runtime.
                }

                // Errors always go to stderr; other levels only when mirroring is enabled.
                if (_mirrorToStderr || level >= AioLogLevel.Error)
                {
                    try
                    {
                        Console.Error.WriteLine(line);
                    }
                    catch
                    {
                        // Ignore stderr failures.
                    }
                }
            }
        }

        /// <summary>
        /// Creates a plugin-scoped logger facade that tags every message with a plugin identifier.
        /// </summary>
        /// <param name="pluginId">The plugin identifier attached to log entries.</param>
        /// <returns>An <see cref="IPluginLogger"/> delegating to this logger.</returns>
        /// <remarks>
        /// The returned facade shares this logger's level and sinks.
        /// </remarks>
        /// <example>
        /// <code>
        /// var pluginLogger = logger.ForPlugin("acme.tools");
        /// pluginLogger.Info("Plugin initialized.");
        /// </code>
        /// </example>
        public IPluginLogger ForPlugin(string pluginId) => new PluginLogger(this, pluginId);

        /// <summary>
        /// Parses a textual log level into an <see cref="AioLogLevel"/> value.
        /// </summary>
        /// <param name="level">The level text to parse; matching is case-insensitive and whitespace-trimmed.</param>
        /// <returns>
        /// The matching level, or <see cref="AioLogLevel.Info"/> when the text is missing or
        /// unrecognized.
        /// </returns>
        /// <remarks>
        /// Accepts the aliases <c>trace</c> for debug, <c>warning</c> for warn and
        /// <c>critical</c> for error.
        /// </remarks>
        /// <example>
        /// <code>
        /// var level = AioLogger.ParseLevel("critical"); // AioLogLevel.Error
        /// </code>
        /// </example>
        public static AioLogLevel ParseLevel(string? level)
        {
            return level?.Trim().ToLowerInvariant() switch
            {
                "debug" or "trace" => AioLogLevel.Debug,
                "warn" or "warning" => AioLogLevel.Warn,
                "error" or "critical" => AioLogLevel.Error,
                _ => AioLogLevel.Info
            };
        }

        /// <summary>
        /// Disposes the underlying log file writer, releasing the file handle.
        /// </summary>
        /// <remarks>
        /// Disposal is synchronized with active log calls. Subsequent log calls safely become
        /// no-ops for the file sink (or may write to a disposed writer whose error is swallowed).
        /// </remarks>
        /// <example>
        /// <code>
        /// logger.Dispose();
        /// </code>
        /// </example>
        public void Dispose()
        {
            // Dispose under the lock so no write overlaps stream disposal.
            lock (_gate)
            {
                _writer?.Dispose();
            }
        }

        /// <summary>
        /// Plugin-scoped logger adapter that forwards messages with a fixed plugin identifier.
        /// </summary>
        /// <param name="logger">The parent logger receiving all messages.</param>
        /// <param name="pluginId">The plugin identifier attached to every emitted message.</param>
        /// <remarks>
        /// This nested adapter is exposed only through <see cref="ForPlugin"/>.
        /// </remarks>
        private sealed class PluginLogger(AioLogger logger, string pluginId) : IPluginLogger
        {
            /// <summary>
            /// Logs a debug message for the plugin.
            /// </summary>
            /// <param name="message">The message text.</param>
            /// <example>
            /// <code>
            /// pluginLogger.Debug("Loaded 3 optional entries.");
            /// </code>
            /// </example>
            public void Debug(string message) => logger.Log(AioLogLevel.Debug, message, pluginId: pluginId);

            /// <summary>
            /// Logs an informational message for the plugin.
            /// </summary>
            /// <param name="message">The message text.</param>
            /// <example>
            /// <code>
            /// pluginLogger.Info("Plugin initialised.");
            /// </code>
            /// </example>
            public void Info(string message) => logger.Log(AioLogLevel.Info, message, pluginId: pluginId);

            /// <summary>
            /// Logs a warning message for the plugin.
            /// </summary>
            /// <param name="message">The message text.</param>
            /// <example>
            /// <code>
            /// pluginLogger.Warn("Optional setting was not provided; using defaults.");
            /// </code>
            /// </example>
            public void Warn(string message) => logger.Log(AioLogLevel.Warn, message, pluginId: pluginId);

            /// <summary>
            /// Logs an error message for the plugin, optionally including an exception.
            /// </summary>
            /// <param name="message">The message text.</param>
            /// <param name="exception">The exception to include, if any.</param>
            /// <example>
            /// <code>
            /// try
            /// {
            ///     await DoWorkAsync();
            /// }
            /// catch (Exception ex)
            /// {
            ///     pluginLogger.Error("Work item failed.", ex);
            /// }
            /// </code>
            /// </example>
            public void Error(string message, Exception? exception = null) =>
                logger.Log(AioLogLevel.Error, message, exception, pluginId);
        }
    }
}
