<div align="center">

<img src="https://raw.githubusercontent.com/aio-mcp/core/main/docs/assets/images/logo.svg" width="400" alt="AIO MCP" />

### All-in-One Model Context Protocol Platform

[![Build](https://github.com/aio-mcp/core/actions/workflows/ci.yml/badge.svg)](https://github.com/aio-mcp/core/actions/workflows/ci.yml)
[![NuGet AIO.Core](https://img.shields.io/nuget/v/AIO.Core?label=AIO.Core&logo=nuget&color=004880)](https://www.nuget.org/packages/AIO.Core)
[![NuGet AIO.Sdk](https://img.shields.io/nuget/v/AIO.Sdk?label=AIO.Sdk&logo=nuget&color=004880)](https://www.nuget.org/packages/AIO.Sdk)
[![Docs](https://img.shields.io/badge/docs-aio--mcp.github.io%2Fcore-0f766e?logo=readthedocs&logoColor=white)](https://aio-mcp.github.io/core/)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)

[Documentation](https://aio-mcp.github.io/core/) · [Installation](https://aio-mcp.github.io/core/install/) · [Getting Started](https://aio-mcp.github.io/core/getting-started/) · [Plugins](https://aio-mcp.github.io/core/plugins/)

</div>

---

AIO MCP is a command-line platform for the [Model Context Protocol](https://modelcontextprotocol.io/).

The `aio-mcp` CLI runs an MCP server over stdio. It discovers capabilities contributed by plugins, lets a model find what it needs through task categories, executes deterministic operations, and returns structured results. Other plugins can enrich those results.

## Install the CLI

```bash
dotnet tool install --global AIO.Core
```

This installs the `aio-mcp` command:

```bash
aio-mcp --version
```

Then configure it in your MCP client. Guides are available for:

- [opencode](https://aio-mcp.github.io/core/install/#opencode)
- [Claude Code](https://aio-mcp.github.io/core/install/#claude-code)
- [Claude Desktop](https://aio-mcp.github.io/core/install/#claude-desktop)
- [Codex CLI](https://aio-mcp.github.io/core/install/#codex-cli)
- [Cursor](https://aio-mcp.github.io/core/install/#cursor)
- [VS Code](https://aio-mcp.github.io/core/install/#vs-code)

## Packages

| Package | Type | Description |
|---|---|---|
| [**AIO.Core**](https://www.nuget.org/packages/AIO.Core) | .NET tool | The `aio-mcp` command-line MCP server and runtime. |
| [**AIO.Sdk**](https://www.nuget.org/packages/AIO.Sdk) | Library | The plugin contract used to build plugins. |

Plugin authors reference the SDK library:

```bash
dotnet add package AIO.Sdk
```

Plugins live in their own repositories. This repository contains the CLI/runtime and the plugin SDK.

## What it does

- **Progressive discovery** — models see compact capability summaries first and request details only when needed.
- **Deterministic execution** — parsing, diffing, hashing and analysis run in specialised engines rather than in the model.
- **Composition** — capabilities can invoke other capabilities and share intermediate results.
- **Result enrichment** — plugins can add findings to results they did not produce, with provenance preserved.
- **Event bus** — plugins publish and subscribe to shared events through `IPluginContext.Events`.
- **Project context** — project structure, languages, dependencies and tests are shared across capabilities.
- **Permissions** — capabilities declare what access they need, and policy decides what is granted.
- **Built-in help and authoring** — the always-active, trusted `aio.core` plugin contributes `aio.guide.explain` (explains anything about AIO MCP), `aio.plugin.create` (scaffolds an empty or sample plugin project), `aio.plugin.test` (builds and smoke-tests a local plugin in dev mode), help task categories and six authoring/platform skills (`aio-plugin-authoring`, `aio-plugin-capabilities`, `aio-plugin-extensions`, `aio-plugin-testing`, `aio-plugin-publishing`, `aio-platform-guide`). The model is encouraged to use this built-in knowledge and related skills after each workflow stage before asking the user, and to present concrete options when user input is needed.
- **Mandatory coding authority and workflow gates** — AIO MCP coordinates the lifecycle while CodeIntelligence (`aio.code-intelligence`) owns coding-project identification and code changes; server instructions, tool descriptions and project context establish this contract. Global/project stage configuration (`~/.aio-mcp/stages.json`, `.aio-mcp.json`) drives gated `get_stage`, `check_in` and `set_stage` transitions with mandatory stack identification, skill discovery/loading, check-ins and mutation blocking until implementation; resources include `aio://stages` and `aio://workflow`.

## Build a plugin

The [plugin guide](https://aio-mcp.github.io/core/plugins/) walks through creating a plugin project, adding a manifest and installing it locally. The [plugin recipes](https://aio-mcp.github.io/core/plugins/recipes/) page shows working examples for capabilities, file handlers, skills, enrichers, context providers, tools, resources and capability composition.

An MCP client can also build plugins through the built-in `aio.core` capabilities: `aio.plugin.create` scaffolds an empty or sample project, `aio.plugin.test` builds and smoke-tests it, and `aio.guide.explain` returns complete guides and related skills for any AIO MCP topic.

## Documentation

- [Introduction](https://aio-mcp.github.io/core/)
- [Installation](https://aio-mcp.github.io/core/install/)
- [Getting Started](https://aio-mcp.github.io/core/getting-started/)
- [Core Concepts](https://aio-mcp.github.io/core/concepts/)
- [Building Plugins](https://aio-mcp.github.io/core/plugins/)
- [Plugin Recipes](https://aio-mcp.github.io/core/plugins/recipes/)
- [Workflow Stages](https://aio-mcp.github.io/core/stages/)
- [Event Bus](https://aio-mcp.github.io/core/events/)

## Contributing

Issues and pull requests are welcome. New functionality should generally be contributed as a plugin in its own repository; changes here should keep the CLI/runtime and SDK small and domain-agnostic.
