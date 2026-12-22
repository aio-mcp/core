---
layout: doc
title: Plugin Recipes
description: Copy-paste examples for capabilities, file handlers, skills, enrichers, context providers, tools, resources, events and capability composition in AIO MCP plugins.
permalink: /plugins/recipes/
---

# Plugin Recipes

Each recipe below is a standalone class you can add to a plugin project that references `AIO.Sdk`. Register the classes in your `IAioPlugin.Configure` method.

All examples assume the plugin manifest declares the permissions they use. The recipes that touch files use `FileSystemRead`.

## Register everything

The `Configure` method is where the pieces are wired together:

```csharp
using AIO.Sdk;
using AIO.Sdk.Categories;
using AIO.Sdk.Skills;

public sealed class AcmePlugin : IAioPlugin
{
    public void Configure(IPluginBuilder builder)
    {
        builder
            .AddCategory(new TaskCategoryDescriptor
            {
                Id = "acme.text",
                Name = "Text Files",
                Description = "Inspect and work with text files.",
                Capabilities = ["acme.words.count", "acme.words.summary"],
                Skills = ["acme-text-stats"]
            })
            .AddCapability<WordCountCapability>()
            .AddCapability<WordSummaryCapability>()
            .AddFileType<CsvFileType>()
            .AddFileHandler<CsvFileHandler>()
            .AddSkill(new SkillDescriptor
            {
                Id = "acme-text-stats",
                Name = "Text Statistics",
                Description = "How to count words and summarise text files.",
                Instructions = """
                    Use acme.words.count to measure a single file.
                    Use acme.words.summary when you only need the result of a count.
                    Report the file path alongside the numbers.
                    """,
                RequiredCapabilities = ["acme.words.count"],
                Categories = ["acme.text"],
                Examples = ["Count the words in README.md."]
            })
            .AddEnricher<ConsoleLogEnricher>()
            .AddContextProvider<ChangelogContextProvider>()
            .AddTool<ProjectStatsTool>()
            .AddResource<PluginReadmeResource>();
    }
}
```

## File type and file handler

A file type declares the extensions, MIME types, content signatures and operations a format supports. A file handler implements those operations. Register both with `AddFileType<T>()` and `AddFileHandler<T>()`.

```csharp
using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Files;

public sealed class CsvFileType : IFileTypeProvider
{
    public FileTypeDescriptor Describe() => new()
    {
        Id = "acme.file.csv",
        Name = "CSV",
        Description = "Comma-separated values.",
        Extensions = [".csv"],
        MimeTypes = ["text/csv"],
        Operations = ["inspect"],
        Categories = ["acme.text"],
        Capabilities = ["acme.words.count"]
    };
}

public sealed class CsvFileHandler : IFileHandler
{
    public FileHandlerDescriptor Describe() => new()
    {
        Id = "acme.csv-handler",
        FileTypeId = "acme.file.csv",
        Name = "CSV Inspector",
        Description = "Reports row and column counts for a CSV file.",
        Operations = ["inspect"],
        Capabilities = ["acme.words.count"],
        Permissions = [AioPermission.FileSystemRead]
    };

    public async Task<FileHandlerResult> HandleAsync(
        FileHandlerRequest request,
        IPluginContext services,
        CancellationToken cancellationToken)
    {
        var lines = await File.ReadAllLinesAsync(request.AbsolutePath, cancellationToken);
        var columns = lines.Length == 0 ? 0 : lines[0].Split(',').Length;

        return FileHandlerResult.Ok(new JsonObject
        {
            ["path"] = request.ProjectRelativePath,
            ["rows"] = lines.Length,
            ["columns"] = columns
        });
    }
}
```

Once registered, the model can discover the handler with the `get_file_handlers` tool and run it with `execute_file_handler`.

## Enricher

An enricher subscribes to a capability id, a category, or a result type and adds findings to a result it did not produce. This one inspects `code.review_context` results and flags added `Console.WriteLine` lines.

```csharp
using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Enrichment;

public sealed class ConsoleLogEnricher : IEnricher
{
    public EnrichmentProviderDescriptor Describe() => new()
    {
        Id = "acme.review.console-log",
        Name = "Console Log Check",
        Description = "Flags added Console.WriteLine calls in review contexts.",
        ResultTypes = ["review-context"],
        Categories = ["software.code-review"],
        OutputTypes = ["acme.review.findings"]
    };

    public Task<EnrichmentContribution?> EnrichAsync(
        EnrichmentContext context,
        IPluginContext services,
        CancellationToken cancellationToken)
    {
        var findings = new List<EnrichmentFinding>();
        var files = context.Output?["changes"]?["files"] as JsonArray;

        foreach (var file in files?.OfType<JsonObject>() ?? [])
        {
            var path = file["path"]?.GetValue<string>();
            var patch = file["patch"]?.GetValue<string>();
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(patch))
            {
                continue;
            }

            var line = 0;
            foreach (var raw in patch!.Split('\n'))
            {
                var text = raw.TrimEnd('\r');
                if (text.StartsWith("@@", StringComparison.Ordinal))
                {
                    if (int.TryParse(text.Split('+').ElementAtOrDefault(1)?.Split(',', ' ')[0], out var start))
                    {
                        line = start;
                    }

                    continue;
                }

                if (text.StartsWith('+') && text.Contains("Console.WriteLine", StringComparison.Ordinal))
                {
                    findings.Add(new EnrichmentFinding
                    {
                        RuleId = "ACME001",
                        Message = "Console.WriteLine added.",
                        Severity = "low",
                        File = path,
                        Location = $"L{line}",
                        Category = "maintainability",
                        Evidence = text[1..].Trim(),
                        SuggestedResolution = "Use structured logging or remove debug output."
                    });
                }

                if (text.StartsWith('+') || text.StartsWith(' '))
                {
                    line++;
                }
            }
        }

        return Task.FromResult<EnrichmentContribution?>(new EnrichmentContribution
        {
            Data = new JsonObject { ["checkedFiles"] = files?.Count ?? 0 },
            Findings = findings
        });
    }
}
```

Enrichment findings are attached under the execution's `enrichments` array with the originating plugin and provider id. The original capability output is never modified.

## Context provider

A context provider contributes project information to the project context snapshot. It can use `request.Incremental` and `request.CachedContributions` to make incremental updates.

```csharp
using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Context;

public sealed class ChangelogContextProvider : IContextProvider
{
    public ContextProviderDescriptor Describe() => new()
    {
        Id = "acme.context.changelog",
        Name = "Changelog Context",
        Description = "Lists the most recent headings from CHANGELOG.md.",
        Categories = ["acme.text"],
        Permissions = [AioPermission.FileSystemRead]
    };

    public async Task<JsonNode?> ProvideAsync(
        ProjectContextRequest request,
        IPluginContext services,
        CancellationToken cancellationToken)
    {
        var path = services.Project.ResolvePath("CHANGELOG.md");
        if (!File.Exists(path))
        {
            return new JsonObject { ["hasChangelog"] = false };
        }

        var headings = new JsonArray();
        await foreach (var line in File.ReadLinesAsync(path, cancellationToken))
        {
            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                headings.Add(line[2..].Trim());
                if (headings.Count == 10)
                {
                    break;
                }
            }
        }

        return new JsonObject
        {
            ["hasChangelog"] = true,
            ["recentHeadings"] = headings
        };
    }
}
```

The result appears in `get_project_context` under `contextProviders["acme.context.changelog"]`.

## MCP tool

A tool provider adds a first-class MCP tool. Tool names must be unique and must not collide with the built-in tools. Prefer a plugin prefix such as `acme_`.

```csharp
using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Tools;

public sealed class ProjectStatsTool : IToolProvider
{
    public ToolDescriptor Describe() => new()
    {
        Name = "acme_project_stats",
        Title = "Project Stats",
        Description = "Returns the project root and a count of files.",
        InputSchema = JsonNode.Parse("""{ "type": "object", "properties": {} }"""),
        Permissions = [AioPermission.FileSystemRead]
    };

    public Task<JsonNode?> CallAsync(
        ToolCallContext context,
        IPluginContext services,
        CancellationToken cancellationToken)
    {
        var count = Directory.EnumerateFiles(context.Project.RootPath, "*", SearchOption.AllDirectories)
            .Take(10_000)
            .Count();

        return Task.FromResult<JsonNode?>(new JsonObject
        {
            ["project"] = context.Project.Name,
            ["fileCount"] = count
        });
    }
}
```

## MCP resource

A resource exposes read-only content by URI. Plugin resources cannot use the reserved `aio://` scheme; use your own scheme such as `acme://`.

```csharp
using AIO.Sdk;
using AIO.Sdk.Tools;

public sealed class PluginReadmeResource : IResourceProvider
{
    public ResourceDescriptor Describe() => new()
    {
        Uri = "acme://text-tools/readme",
        Name = "Acme Text Tools README",
        Title = "Acme Text Tools README",
        Description = "Short documentation for the Acme plugin.",
        MimeType = "text/markdown"
    };

    public Task<ResourceContent?> ReadAsync(
        string uri,
        IPluginContext services,
        CancellationToken cancellationToken)
    {
        return Task.FromResult<ResourceContent?>(new ResourceContent
        {
            Uri = uri,
            MimeType = "text/markdown",
            Text = "# Acme Text Tools\n\nAdds word counting, CSV inspection and a project stats tool."
        });
    }
}
```

## Capability that calls another capability

A capability can invoke another capability through the shared execution context. Arguments are passed as a `JsonElement`; `AioJson.FromObject` converts an object to one. Child results are returned as a `CapabilityResult`, and shared values can be stored with `SetValue` / read with `TryGetValue`.

```csharp
using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;

public sealed class WordSummaryCapability : ICapability
{
    public CapabilityDescriptor Describe() => new()
    {
        Id = "acme.words.summary",
        Name = "Word Count Summary",
        Description = "Calls acme.words.count and returns a short summary.",
        Categories = ["acme.text"],
        Outputs = ["text-summary"]
    };

    public async Task<CapabilityResult> ExecuteAsync(
        CapabilityInvocation invocation,
        CancellationToken cancellationToken)
    {
        var path = invocation.GetStringArgument("path");
        if (string.IsNullOrWhiteSpace(path))
        {
            return CapabilityResult.Fail("The 'path' argument is required.", "invalid_arguments");
        }

        var child = await invocation.Execution.InvokeAsync(
            "acme.words.count",
            AioJson.FromObject(new { path }),
            cancellationToken);

        if (!child.Success)
        {
            return CapabilityResult.Fail(
                child.Error ?? "Word count failed.",
                child.ErrorCode ?? "child_failed");
        }

        invocation.Execution.SetValue("acme.words.last", child.Output?.DeepClone());
        invocation.Execution.ReportProgress(100, "Summary ready.");

        return CapabilityResult.Ok(new JsonObject
        {
            ["path"] = path,
            ["summary"] = $"Counted words in {path}.",
            ["stats"] = child.Output?.DeepClone()
        });
    }
}
```

Core properties such as `invocation.Services.Project`, `invocation.Services.Storage`, `invocation.Services.Logger`, `invocation.Services.Configuration`, `invocation.Services.Events` and `invocation.Execution` are available inside every handler. For example, read a plugin setting like this:

```csharp
var maxWords = invocation.Services.Configuration.TryGetProperty("maxWords", out var value) &&
               value.TryGetInt32(out var configured)
    ? configured
    : 1000;
```

## Events

Plugins publish and subscribe through the shared event bus on `IPluginContext.Events`. Define domain events in your plugin's own SDK or contract assembly — not in `AIO.Sdk` — so other plugins can reference the same type.

Subscribe during initialisation, and dispose the subscription during deactivation:

```csharp
using AIO.Sdk;
using AIO.Sdk.Eventing;

public sealed record WordCountedEvent : AioEvent
{
    public override string EventType => "acme.words.counted";

    public required string Path { get; init; }
    public int Words { get; init; }
}

public sealed class AcmeEventsPlugin : IAioPlugin, IAioPluginLifecycle
{
    private IDisposable? _subscription;

    public void Configure(IPluginBuilder builder)
    {
    }

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        _subscription = context.Events.Subscribe<WordCountedEvent>(async (evt, cancellationToken) =>
        {
            var existing = await context.Storage.ReadTextAsync("word-counts.txt", cancellationToken) ?? "";
            await context.Storage.WriteTextAsync(
                "word-counts.txt",
                existing + $"{evt.Path}: {evt.Words}\n",
                cancellationToken);
        });
        return Task.CompletedTask;
    }

    public Task ActivateAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        return Task.CompletedTask;
    }
}
```

Publish from a capability through the invocation services:

```csharp
await invocation.Services.Events.PublishAsync(new WordCountedEvent
{
    SourcePluginId = invocation.Services.PluginId,
    Path = path,
    Words = words
}, cancellationToken);
```

The host also publishes `PluginLifecycleEvent` when plugins activate, deactivate, install or fail to load. See [Event Bus]({{ '/events/' | relative_url }}) for ordering, failure, cancellation and versioning behaviour.

## Next steps

- [Building Plugins]({{ '/plugins/' | relative_url }}) — project setup, manifest and local installation.
- [Core Concepts]({{ '/concepts/' | relative_url }}) — how capabilities, execution and enrichment fit together.
- [Event Bus]({{ '/events/' | relative_url }}) — event contracts, ordering, failures and cross-plugin type identity.
- [Installation]({{ '/install/' | relative_url }}) — connect the CLI to your MCP client.
