using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Capabilities;

namespace AIO.Core.BuiltIn
{
    /// <summary>
    /// Builds a local AIO MCP plugin project and verifies that it loads in development mode,
    /// optionally smoke-testing a capability through the execution pipeline.
    /// </summary>
    internal sealed class PluginTestCapability : ICapability
    {
        public const string CapabilityId = "aio.plugin.test";

        public CapabilityDescriptor Describe() => new()
        {
            Id = CapabilityId,
            Name = "Build & Test AIO MCP Plugin",
            Description =
                "Builds a local AIO MCP plugin project with dotnet, then loads it through aio-mcp dev " +
                "commands against an isolated home to verify the plugin activates and its capabilities/tools " +
                "are available. Optionally runs a smoke test of one capability with call-capability. " +
                "Returns exact commands, build output, plugin state, capabilities, diagnostics and next steps. " +
                "Use before installing or publishing a plugin.",
            Version = "1.0.0",
            Tags =
            [
                "aio-mcp",
                "plugin",
                "test",
                "build",
                "verify",
                "dev",
                "smoke-test",
                "validate",
                "process.execute"
            ],
            Categories = ["aio.plugin-development"],
            Inputs = ["plugin-path"],
            Outputs = ["test-report"],
            Skills = ["aio-plugin-testing", "aio-plugin-authoring"],
            Permissions = [AioPermission.ProcessExecution],
            InputSchema = JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "path": {
                      "type": "string",
                      "description": "Plugin project directory, build output directory, or aio.plugin.json manifest relative to the project root (or absolute inside it). Defaults to '.'."
                    },
                    "configuration": {
                      "type": "string",
                      "enum": ["Debug", "Release"],
                      "description": "Build configuration (default Debug)."
                    },
                    "build": {
                      "type": "boolean",
                      "description": "Run dotnet build when a .csproj is found (default true)."
                    },
                    "check": {
                      "type": "boolean",
                      "description": "Run aio-mcp dev list-actions to verify the plugin loads (default true)."
                    },
                    "tag": {
                      "type": "string",
                      "description": "Optional --tag filter for list-actions."
                    },
                    "capability_id": {
                      "type": "string",
                      "description": "Optional capability id to smoke-test with call-capability after loading."
                    },
                    "arguments": {
                      "type": "object",
                      "description": "Optional JSON arguments object for the capability smoke test."
                    },
                    "timeout_ms": {
                      "type": "integer",
                      "description": "Timeout for each child process in milliseconds (default 120000)."
                    }
                  }
                }
                """),
            OutputSchema = JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "success": { "type": "boolean" },
                    "pluginId": { "type": "string" },
                    "pluginPath": { "type": "string" },
                    "configuration": { "type": "string" },
                    "build": { "type": "object" },
                    "check": { "type": "object" },
                    "smokeTest": { "type": "object" },
                    "devHome": { "type": "string" },
                    "nextSteps": { "type": "array", "items": { "type": "string" } }
                  }
                }
                """)
        };

        public async Task<CapabilityResult> ExecuteAsync(
            CapabilityInvocation invocation,
            CancellationToken cancellationToken)
        {
            var args = invocation.Arguments;
            var requestedPath = JsonUtil.GetString(args, "path");
            if (string.IsNullOrWhiteSpace(requestedPath))
            {
                requestedPath = ".";
            }

            var configurationRaw = JsonUtil.GetString(args, "configuration") ?? "Debug";
            var configuration = configurationRaw.Trim().ToLowerInvariant() switch
            {
                "debug" => "Debug",
                "release" => "Release",
                _ => null
            };
            if (configuration is null)
            {
                return CapabilityResult.Fail(
                    $"Unsupported configuration '{configurationRaw}'. Use Debug or Release.",
                    "invalid_arguments");
            }

            var build = JsonUtil.GetBool(args, "build", true);
            var check = JsonUtil.GetBool(args, "check", true);
            var tag = JsonUtil.GetString(args, "tag");
            var capabilityId = JsonUtil.GetString(args, "capability_id");
            var timeoutMs = Math.Clamp(JsonUtil.GetInt(args, "timeout_ms", 120_000), 1_000, 1_800_000);
            var capabilityArgumentsJson = "{}";
            if (args.TryGetProperty("arguments", out var argumentsElement) &&
                argumentsElement.ValueKind == JsonValueKind.Object)
            {
                capabilityArgumentsJson = argumentsElement.GetRawText();
            }

            string resolvedPath;
            try
            {
                resolvedPath = invocation.Services.Project.ResolvePath(requestedPath);
            }
            catch (UnauthorizedAccessException ex)
            {
                return CapabilityResult.Fail(ex.Message, "path_outside_project");
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return CapabilityResult.Fail(ex.Message, "invalid_path");
            }

            if (!File.Exists(resolvedPath) && !Directory.Exists(resolvedPath))
            {
                return CapabilityResult.Fail(
                    $"Plugin path '{requestedPath}' was not found in the project.",
                    "path_not_found");
            }

            string pluginDirectory;
            string pluginArgument;
            if (File.Exists(resolvedPath))
            {
                if (!resolvedPath.EndsWith(".plugin.json", StringComparison.OrdinalIgnoreCase))
                {
                    return CapabilityResult.Fail(
                        "When 'path' is a file it must be a *.plugin.json manifest.",
                        "invalid_path");
                }

                pluginDirectory = Path.GetDirectoryName(resolvedPath)!;
                pluginArgument = resolvedPath;
            }
            else
            {
                pluginDirectory = resolvedPath;
                pluginArgument = resolvedPath;
            }

            var projectRelativePath = BuiltInPlugin.ToProjectRelativePath(invocation.Services.Project, resolvedPath);
            var pluginRelativeDirectory = BuiltInPlugin.ToProjectRelativePath(invocation.Services.Project, pluginDirectory);
            var csprojPath = Directory.Exists(pluginDirectory)
                ? Directory.EnumerateFiles(pluginDirectory, "*.csproj", SearchOption.TopDirectoryOnly)
                    .OrderBy(path => path, StringComparer.Ordinal)
                    .FirstOrDefault()
                : null;

            var buildReport = new JsonObject
            {
                ["ran"] = false,
                ["skipped"] = !build || csprojPath is null,
                ["reason"] = !build ? "build=false" : csprojPath is null ? "No .csproj file found; testing existing output." : null
            };

            var cliAssembly = typeof(BuiltInPlugin).Assembly.Location;

            if (build && csprojPath is not null)
            {
                var buildArgs = new List<string> { "build", csprojPath, "-c", configuration, "--nologo" };
                var buildResult = await RunProcessAsync(
                    "dotnet",
                    buildArgs,
                    pluginDirectory,
                    timeoutMs,
                    cancellationToken);

                if (!buildResult.Started)
                {
                    return CapabilityResult.Fail(
                        $"Could not start dotnet build: {buildResult.Error}",
                        "process_start_failed");
                }

                buildReport = new JsonObject
                {
                    ["ran"] = true,
                    ["skipped"] = false,
                    ["command"] = buildResult.Command,
                    ["exitCode"] = buildResult.ExitCode,
                    ["timedOut"] = buildResult.TimedOut,
                    ["durationMs"] = buildResult.DurationMs,
                    ["outputTail"] = Tail(CombineOutput(buildResult), 6000)
                };

                if (buildResult.TimedOut)
                {
                    return CapabilityResult.Fail(
                        $"dotnet build timed out after {timeoutMs} ms. Output: {Tail(CombineOutput(buildResult), 1500)}",
                        "build_timeout");
                }

                if (buildResult.ExitCode != 0)
                {
                    return CapabilityResult.Fail(
                        $"dotnet build failed (exit {buildResult.ExitCode}): {Tail(CombineOutput(buildResult), 2500)}",
                        "build_failed");
                }
            }

            var manifestInfo = ReadManifestInfo(pluginDirectory, configuration);
            var pluginId = manifestInfo?.Id;

            // Prefer the explicit build output folder when a manifest is present there so multiple
            // configurations do not cause duplicate-plugin noise.
            var testTarget = pluginArgument;
            if (Directory.Exists(pluginDirectory))
            {
                var binConfig = Path.Combine(pluginDirectory, "bin", configuration);
                if (Directory.Exists(binConfig))
                {
                    var outputManifest = Directory.EnumerateFiles(binConfig, "*.plugin.json", SearchOption.AllDirectories)
                        .OrderBy(path => path, StringComparer.Ordinal)
                        .FirstOrDefault();
                    if (outputManifest is not null)
                    {
                        testTarget = Path.GetDirectoryName(outputManifest)!;
                        manifestInfo = ReadManifestInfo(testTarget, configuration) ?? manifestInfo;
                        pluginId ??= manifestInfo?.Id;
                    }
                }
            }

            if (check && string.IsNullOrWhiteSpace(pluginId))
            {
                return CapabilityResult.Fail(
                    $"No readable *.plugin.json manifest found for plugin path '{projectRelativePath}'. " +
                    "Ensure aio.plugin.json is copied to build output.",
                    "manifest_not_found");
            }

            var devHome = Path.Combine(pluginDirectory, "obj", "aio-mcp-test-home");
            Directory.CreateDirectory(devHome);
            var checkReport = new JsonObject { ["ran"] = false };
            JsonObject? smokeReport = null;

            if (check)
            {
                var listArgs = new List<string>
                {
                    cliAssembly,
                    "dev",
                    testTarget,
                    "list-actions",
                    "--project",
                    invocation.Services.Project.RootPath,
                    "--home",
                    devHome
                };
                if (!string.IsNullOrWhiteSpace(tag))
                {
                    listArgs.Add("--tag");
                    listArgs.Add(tag);
                }

                var listResult = await RunProcessAsync("dotnet", listArgs, pluginDirectory, timeoutMs, cancellationToken);
                if (!listResult.Started)
                {
                    return CapabilityResult.Fail(
                        $"Could not start dev verification: {listResult.Error}",
                        "process_start_failed");
                }

                if (listResult.TimedOut)
                {
                    return CapabilityResult.Fail(
                        $"Dev verification timed out after {timeoutMs} ms.",
                        "dev_timeout");
                }

                JsonObject? listing = null;
                try
                {
                    listing = JsonNode.Parse(listResult.StdOut) as JsonObject;
                }
                catch (JsonException)
                {
                    listing = null;
                }

                if (listing is null)
                {
                    return CapabilityResult.Fail(
                        $"Dev verification did not return JSON (exit {listResult.ExitCode}): {Tail(CombineOutput(listResult), 2500)}",
                        "dev_command_failed");
                }

                var pluginEntry = (listing["plugins"] as JsonArray)?
                    .OfType<JsonObject>()
                    .FirstOrDefault(plugin => string.Equals(plugin["id"]?.GetValue<string>(), pluginId, StringComparison.OrdinalIgnoreCase));
                var pluginState = pluginEntry?["state"]?.GetValue<string>() ?? "missing";
                var pluginError = pluginEntry?["error"]?.GetValue<string>();
                var diagnostics = listing["diagnostics"] as JsonArray ?? [];
                var actions = (listing["actions"] as JsonArray ?? [])
                    .OfType<JsonObject>()
                    .Where(action => string.Equals(action["pluginId"]?.GetValue<string>(), pluginId, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                var capabilityNames = new JsonArray();
                var toolNames = new JsonArray();
                foreach (var action in actions)
                {
                    var kind = action["kind"]?.GetValue<string>();
                    var name = action["name"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    if (string.Equals(kind, "tool", StringComparison.OrdinalIgnoreCase))
                    {
                        toolNames.Add(name);
                    }
                    else
                    {
                        capabilityNames.Add(name);
                    }
                }

                var skillIds = new JsonArray();
                foreach (var skill in manifestInfo?.SkillIds ?? [])
                {
                    skillIds.Add(skill);
                }

                checkReport = new JsonObject
                {
                    ["ran"] = true,
                    ["command"] = listResult.Command,
                    ["exitCode"] = listResult.ExitCode,
                    ["pluginId"] = pluginId,
                    ["pluginState"] = pluginState,
                    ["pluginError"] = pluginError,
                    ["capabilityCount"] = capabilityNames.Count,
                    ["capabilities"] = capabilityNames,
                    ["toolCount"] = toolNames.Count,
                    ["tools"] = toolNames,
                    ["manifestSkills"] = skillIds,
                    ["diagnostics"] = diagnostics.DeepClone()
                };

                if (!string.Equals(pluginState, "active", StringComparison.OrdinalIgnoreCase))
                {
                    return CapabilityResult.Fail(
                        $"Plugin '{pluginId}' did not activate in dev mode (state: {pluginState}" +
                        (string.IsNullOrWhiteSpace(pluginError) ? "" : $", error: {pluginError}") +
                        $"). Diagnostics: {Tail(diagnostics.ToJsonString(), 2000)}",
                        "plugin_not_active");
                }

                if (!string.IsNullOrWhiteSpace(capabilityId))
                {
                    var callArgs = new List<string>
                    {
                        cliAssembly,
                        "dev",
                        testTarget,
                        "call-capability",
                        capabilityId,
                        capabilityArgumentsJson,
                        "--project",
                        invocation.Services.Project.RootPath,
                        "--home",
                        devHome
                    };

                    var callResult = await RunProcessAsync("dotnet", callArgs, pluginDirectory, timeoutMs, cancellationToken);
                    if (!callResult.Started)
                    {
                        return CapabilityResult.Fail(
                            $"Could not start capability smoke test: {callResult.Error}",
                            "process_start_failed");
                    }

                    JsonNode? parsedResult = null;
                    try
                    {
                        parsedResult = JsonNode.Parse(callResult.StdOut);
                    }
                    catch (JsonException)
                    {
                        parsedResult = null;
                    }

                    smokeReport = new JsonObject
                    {
                        ["ran"] = true,
                        ["capabilityId"] = capabilityId,
                        ["command"] = callResult.Command,
                        ["exitCode"] = callResult.ExitCode,
                        ["timedOut"] = callResult.TimedOut,
                        ["durationMs"] = callResult.DurationMs,
                        ["result"] = parsedResult?.DeepClone(),
                        ["outputTail"] = parsedResult is null ? Tail(CombineOutput(callResult), 4000) : null
                    };

                    if (callResult.TimedOut)
                    {
                        return CapabilityResult.Fail(
                            $"Capability smoke test '{capabilityId}' timed out after {timeoutMs} ms.",
                            "smoke_test_timeout");
                    }

                    if (callResult.ExitCode != 0)
                    {
                        return CapabilityResult.Fail(
                            $"Capability smoke test '{capabilityId}' failed (exit {callResult.ExitCode}): " +
                            $"{Tail(parsedResult?.ToJsonString() ?? CombineOutput(callResult), 2500)}",
                            "smoke_test_failed");
                    }
                }
            }

            var output = new JsonObject
            {
                ["success"] = true,
                ["pluginId"] = pluginId,
                ["pluginPath"] = projectRelativePath,
                ["pluginDirectory"] = pluginRelativeDirectory,
                ["testTarget"] = BuiltInPlugin.ToProjectRelativePath(invocation.Services.Project, testTarget),
                ["configuration"] = configuration,
                ["build"] = buildReport,
                ["check"] = checkReport,
                ["smokeTest"] = smokeReport,
                ["devHome"] = BuiltInPlugin.ToProjectRelativePath(invocation.Services.Project, devHome),
                ["commands"] = new JsonArray
                {
                    $"dotnet build {projectRelativePath} -c {configuration}",
                    $"dotnet \"{cliAssembly}\" dev {testTarget} list-actions --project \"{invocation.Services.Project.RootPath}\" --home \"{devHome}\"",
                    $"aio-mcp install {pluginRelativeDirectory}/bin/{configuration}/net10.0 --grant --trust"
                },
                ["nextSteps"] = new JsonArray
                {
                    capabilityId is null
                        ? "Optional: call aio.plugin.test again with capability_id and arguments to smoke-test a capability."
                        : "Review the smokeTest result; fix failures before installing.",
                    "Install with: aio-mcp install <build-output> --grant --trust",
                    "Load related skills/guides (aio.guide.explain, aio-plugin-publishing, aio-plugin-testing) before asking the user about next steps."
                }
            };

            return CapabilityResult.Ok(output);
        }

        private static ManifestInfo? ReadManifestInfo(string pluginDirectory, string configuration)
        {
            if (!Directory.Exists(pluginDirectory))
            {
                return null;
            }

            var candidates = new List<string>();
            var topManifest = Path.Combine(pluginDirectory, "aio.plugin.json");
            if (File.Exists(topManifest))
            {
                candidates.Add(topManifest);
            }

            var binConfig = Path.Combine(pluginDirectory, "bin", configuration);
            if (Directory.Exists(binConfig))
            {
                candidates.AddRange(Directory.EnumerateFiles(binConfig, "*.plugin.json", SearchOption.AllDirectories));
            }

            if (candidates.Count == 0)
            {
                try
                {
                    candidates.AddRange(Directory.EnumerateFiles(pluginDirectory, "*.plugin.json", SearchOption.TopDirectoryOnly));
                }
                catch (IOException)
                {
                    return null;
                }
            }

            foreach (var candidate in candidates.OrderBy(path => path, StringComparer.Ordinal))
            {
                try
                {
                    using var document = JsonDocument.Parse(File.ReadAllText(candidate));
                    var root = document.RootElement;
                    if (!root.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var id = idElement.GetString();
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        continue;
                    }

                    var skills = new List<string>();
                    if (root.TryGetProperty("contributions", out var contributions) &&
                        contributions.ValueKind == JsonValueKind.Object &&
                        contributions.TryGetProperty("skills", out var skillArray) &&
                        skillArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in skillArray.EnumerateArray())
                        {
                            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                            {
                                skills.Add(item.GetString()!);
                            }
                        }
                    }

                    return new ManifestInfo(id, skills);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    // Try the next candidate.
                }
            }

            return null;
        }

        private static async Task<ProcessOutcome> RunProcessAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            int timeoutMs,
            CancellationToken cancellationToken)
        {
            var stopwatch = Stopwatch.StartNew();
            var commandDisplay = fileName + " " + string.Join(' ', arguments.Select(QuoteArgument));
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    WorkingDirectory = workingDirectory,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                foreach (var argument in arguments)
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using var process = new Process { StartInfo = startInfo };
                if (!process.Start())
                {
                    return new ProcessOutcome(false, -1, "", "", false, "Process did not start.", stopwatch.ElapsedMilliseconds, commandDisplay);
                }

                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                var stderrTask = process.StandardError.ReadToEndAsync();

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(timeoutMs);

                var timedOut = false;
                try
                {
                    await process.WaitForExitAsync(timeoutCts.Token);
                }
                catch (OperationCanceledException)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }

                    timedOut = true;
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
                    {
                        // Best-effort cleanup.
                    }

                    try
                    {
                        await process.WaitForExitAsync(CancellationToken.None);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }

                var stdout = await stdoutTask;
                var stderr = await stderrTask;
                stopwatch.Stop();
                return new ProcessOutcome(
                    true,
                    timedOut ? -1 : process.ExitCode,
                    stdout,
                    stderr,
                    timedOut,
                    null,
                    stopwatch.ElapsedMilliseconds,
                    commandDisplay);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                stopwatch.Stop();
                return new ProcessOutcome(false, -1, "", "", false, ex.Message, stopwatch.ElapsedMilliseconds, commandDisplay);
            }
        }

        private static string QuoteArgument(string argument) =>
            argument.Any(char.IsWhiteSpace) ? "\"" + argument.Replace("\"", "\\\"") + "\"" : argument;

        private static string CombineOutput(ProcessOutcome outcome)
        {
            var combined = outcome.StdOut;
            if (!string.IsNullOrWhiteSpace(outcome.StdErr))
            {
                combined = string.IsNullOrEmpty(combined) ? outcome.StdErr : combined + Environment.NewLine + outcome.StdErr;
            }

            return combined.Trim();
        }

        private static string Tail(string text, int maxLength)
        {
            if (text.Length <= maxLength)
            {
                return text;
            }

            return "[...truncated...]\n" + text[^maxLength..];
        }

        private sealed record ManifestInfo(string Id, IReadOnlyList<string> SkillIds);

        private sealed record ProcessOutcome(
            bool Started,
            int ExitCode,
            string StdOut,
            string StdErr,
            bool TimedOut,
            string? Error,
            long DurationMs,
            string Command);
    }
}
