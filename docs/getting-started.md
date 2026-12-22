---
layout: doc
title: Getting Started
description: Install the aio-mcp CLI and plugin SDK, then start building with AIO MCP.
permalink: /getting-started/
---

# Getting Started

AIO MCP has two packages with two different jobs:

| Package | Type | Used for |
|---|---|---|
| **`AIO.Core`** | .NET tool | Running the `aio-mcp` MCP server. |
| **`AIO.Sdk`** | Library | Building plugins. |

## Install the CLI

```bash
dotnet tool install --global AIO.Core
```

Verify the command is available:

```bash
aio-mcp --version
```

When an MCP client launches `aio-mcp`, it starts an MCP server over stdio using the current working directory as the project. Nothing is printed to stdout except MCP messages, so it can be used directly in harness configuration.

## Install the plugin SDK

If you are writing a plugin, add `AIO.Sdk` to your plugin project:

```bash
dotnet add package AIO.Sdk
```

Plugin projects compile against the SDK and are installed into the CLI's extensions directory:

```bash
aio-mcp install ./bin/Release/net10.0 --grant --trust
```

See [Building Plugins]({{ '/plugins/' | relative_url }}) for a complete walkthrough.

## Connect a client

The [installation guide]({{ '/install/' | relative_url }}) has configuration examples for opencode, Claude Code, Claude Desktop, Codex CLI, Cursor and VS Code.

## What happens at runtime

- The CLI discovers plugins in `~/.aiomcp/extensions/` and loads compatible ones.
- If a project contains `aio.config`, project settings and plugin enablement are read from it automatically.
- The MCP client connects and receives dynamic instructions describing the narrowing/discovery workflow and the launched project's directories, files, languages, file types and relevant skills (also available at `aio://instructions`).
- The model discovers capabilities through task categories, loads relevant skills, and executes capabilities by id.
- Plugins can enrich results produced by other plugins.
- Plugins can publish and subscribe to events on the shared event bus (`IPluginContext.Events`).

## Next steps

- [Installation]({{ '/install/' | relative_url }}) — connect the CLI to your MCP client.
- [Core Concepts]({{ '/concepts/' | relative_url }}) — capabilities, categories, skills, execution and enrichment.
- [Building Plugins]({{ '/plugins/' | relative_url }}) — create your first plugin.
- [Plugin Recipes]({{ '/plugins/recipes/' | relative_url }}) — copy-paste examples for every SDK extension point.
- [Event Bus]({{ '/events/' | relative_url }}) — publish and subscribe to events between plugins.
