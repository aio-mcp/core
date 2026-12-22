---
layout: doc
title: Building Plugins
description: Create, build and install your first plugin for AIO MCP using the public AIO.Sdk package.
permalink: /plugins/
---

# Building Plugins

A plugin is a .NET class library that references `AIO.Sdk`. It declares its functionality in a small manifest and is installed into the CLI's extensions directory. Plugins live in their own repositories.

Looking to install an existing plugin from NuGet, Git/GitHub, or a local build? See [Installing Plugins]({{ '/plugins/install/' | relative_url }}).

## 1. Create the project

```bash
dotnet new classlib -n Acme.Plugin
cd Acme.Plugin
dotnet add package AIO.Sdk
```

## 2. Write a plugin

A plugin implements `IAioPlugin`. The `Configure` method receives an `IPluginBuilder` and registers whatever the plugin contributes. This example adds a category and a capability that counts words in a file:

```csharp
using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AIO.Sdk.Categories;

namespace Acme.Plugin;

public sealed class AcmePlugin : IAioPlugin
{
    public void Configure(IPluginBuilder builder)
    {
        builder
            .AddCategory(new TaskCategoryDescriptor
            {
                Id = "acme.text",
                Name = "Text Files",
                Description = "Inspect and process text files.",
                Capabilities = ["acme.words.count"]
            })
            .AddCapability<WordCountCapability>();
    }
}

public sealed class WordCountCapability : ICapability
{
    public CapabilityDescriptor Describe() => new()
    {
        Id = "acme.words.count",
        Name = "Count Words",
        Description = "Counts words and lines in a project text file.",
        Categories = ["acme.text"],
        Inputs = ["file"],
        Outputs = ["text-stats"],
        Permissions = [AioPermission.FileSystemRead],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["path"],
              "properties": {
                "path": { "type": "string", "description": "Path relative to the project root." }
              }
            }
            """)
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

        try
        {
            var absolutePath = invocation.Services.Project.ResolvePath(path);
            if (!File.Exists(absolutePath))
            {
                return CapabilityResult.Fail($"File '{path}' was not found.", "file_not_found");
            }

            var text = await File.ReadAllTextAsync(absolutePath, cancellationToken);
            var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            var lines = text.Length == 0 ? 0 : text.Replace("\r\n", "\n").Split('\n').Length;

            return CapabilityResult.Ok(new { path, words, lines });
        }
        catch (UnauthorizedAccessException ex)
        {
            return CapabilityResult.Fail(ex.Message, "path_outside_project");
        }
    }
}
```

The capability returns structured data through `CapabilityResult.Ok`. When it is executed over MCP, the result envelope includes the execution id, status, warnings, enrichment contributions and a result reference.

## 3. Add a manifest

Create `aio.plugin.json` next to the project and make sure it is copied to the build output:

```json
{
  "id": "acme.text-tools",
  "name": "Acme Text Tools",
  "version": "1.0.0",
  "description": "Text file utilities.",
  "publisher": "Acme",
  "sdkVersion": "1.0.0",
  "entryAssembly": "Acme.Plugin.dll",
  "entryType": "Acme.Plugin.AcmePlugin",
  "permissions": ["FileSystemRead"]
}
```

Add this item to `Acme.Plugin.csproj` so the manifest is included in the output:

```xml
<ItemGroup>
  <None Include="aio.plugin.json" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

Permissions declared in the manifest must include every permission used by the plugin's capabilities and handlers. `FileSystemRead` and `GitRead` are granted by default; write, network and process permissions require an explicit grant.

## 4. Build and install

```bash
dotnet build -c Release
aio-mcp install ./bin/Release/net10.0 --grant --trust
```

The CLI copies the plugin into `~/.aiomcp/extensions/acme.text-tools/1.0.0/`.

- `--grant` grants the permissions declared in the manifest to this plugin.
- `--trust` marks the plugin and its skills as trusted. Without it, skill instructions are returned with an untrusted-content warning.

Restart your MCP client, or reconnect the `aio-mcp` server, so the new plugin is loaded.

## Optional lifecycle hooks

Implement `IAioPluginLifecycle` when a plugin needs to prepare or release resources:

```csharp
using AIO.Sdk.Eventing;

public sealed class AcmePlugin : IAioPlugin, IAioPluginLifecycle
{
    private IPluginContext? _context;
    private IDisposable? _subscription;

    public void Configure(IPluginBuilder builder)
    {
        // Register contributions here.
    }

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        _context = context;
        context.Logger.Info("Acme plugin initialised.");

        _subscription = context.Events.Subscribe<PluginLifecycleEvent>((evt, cancellationToken) =>
        {
            context.Logger.Info($"{evt.PluginId} is now {evt.Status}.");
            return Task.CompletedTask;
        });
        return Task.CompletedTask;
    }

    public async Task ActivateAsync(CancellationToken cancellationToken)
    {
        if (_context is not null)
        {
            var previous = await _context.Storage.ReadTextAsync("runs.txt", cancellationToken) ?? "";
            await _context.Storage.WriteTextAsync("runs.txt", previous + "activated\n", cancellationToken);
        }
    }

    public Task DeactivateAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        return Task.CompletedTask;
    }
}
```

Plugin storage is isolated at `~/.aiomcp/plugins/{plugin-id}/`. Use `context.Storage`, `context.Logger`, `context.Configuration`, `context.Project` and `context.Events` instead of hard-coded paths or private buses. See [Event Bus]({{ '/events/' | relative_url }}) for publishing, subscribing, ordering and failure semantics.

## What next?

The SDK has more than capabilities. The [Plugin Recipes]({{ '/plugins/recipes/' | relative_url }}) page has copy-paste examples for file types and handlers, skills, enrichers, context providers, tools, resources, and capabilities that call other capabilities.
