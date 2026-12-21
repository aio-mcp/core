using System.Text;
using AIO.Sdk;

namespace AIO.Core.Logging;

public enum AioLogLevel
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Warning = Warn,
    Error = 3
}

/// <summary>
/// Thread-safe file and stderr logger. stdout is never written to because it is reserved for MCP.
/// </summary>
public sealed class AioLogger : IDisposable
{
    private readonly object _gate = new();
    private readonly StreamWriter? _writer;
    private readonly bool _mirrorToStderr;
    private AioLogLevel _minimumLevel;

    public AioLogger(string? logFilePath, string minimumLevel = "info", bool mirrorToStderr = false)
    {
        _mirrorToStderr = mirrorToStderr;
        _minimumLevel = ParseLevel(minimumLevel);
        if (!string.IsNullOrWhiteSpace(logFilePath))
        {
            var directory = Path.GetDirectoryName(logFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var stream = new FileStream(logFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            };
        }
    }

    public string? LogFilePath { get; private init; }

    public void SetLevel(string level)
    {
        lock (_gate)
        {
            _minimumLevel = ParseLevel(level);
        }
    }

    public static AioLogger Create(Configuration.GlobalStorage storage, string minimumLevel = "info")
    {
        return new AioLogger(storage.LogFilePath, minimumLevel)
        {
            LogFilePath = storage.LogFilePath
        };
    }

    public void Log(AioLogLevel level, string message, Exception? exception = null, string? pluginId = null, string? executionId = null)
    {
        lock (_gate)
        {
            if (level < _minimumLevel)
            {
                return;
            }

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

            builder.Append(' ').Append(message.ReplaceLineEndings(" "));
            if (exception is not null)
            {
                builder.Append(" | ").Append(exception.GetType().Name).Append(": ")
                    .Append(exception.Message.ReplaceLineEndings(" "));
            }

            var line = builder.ToString();
            try
            {
                _writer?.WriteLine(line);
            }
            catch
            {
                // Logging must never bring down the runtime.
            }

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

    public IPluginLogger ForPlugin(string pluginId) => new PluginLogger(this, pluginId);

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

    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
        }
    }

    private sealed class PluginLogger(AioLogger logger, string pluginId) : IPluginLogger
    {
        public void Debug(string message) => logger.Log(AioLogLevel.Debug, message, pluginId: pluginId);
        public void Info(string message) => logger.Log(AioLogLevel.Info, message, pluginId: pluginId);
        public void Warn(string message) => logger.Log(AioLogLevel.Warn, message, pluginId: pluginId);
        public void Error(string message, Exception? exception = null) =>
            logger.Log(AioLogLevel.Error, message, exception, pluginId);
    }
}
