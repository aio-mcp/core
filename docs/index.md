---
layout: doc
title: Introduction
description: AIO MCP is a command-line MCP server and plugin platform. The aio-mcp CLI exposes capabilities contributed by plugins through a compact MCP interface.
permalink: /
---

# AIO MCP

AIO MCP is a command-line platform for the [Model Context Protocol](https://modelcontextprotocol.io/).

The `aio-mcp` CLI runs an MCP server over stdio. It discovers capabilities contributed by plugins, lets a model find what it needs through task categories, executes deterministic operations, and returns structured results. Other plugins can enrich those results.

## Install

```bash
dotnet tool install --global AIO.Core
```

This installs the `aio-mcp` command. Plugin authors build against the `AIO.Sdk` package:

```bash
dotnet add package AIO.Sdk
```

## Packages

| Package | Type | Description |
|---|---|---|
| [AIO.Core](https://www.nuget.org/packages/AIO.Core) | .NET tool | The `aio-mcp` CLI and runtime: configuration, plugin loading, registries, execution, enrichment, project context and MCP handling. |
| [AIO.Sdk](https://www.nuget.org/packages/AIO.Sdk) | Library | The plugin contract: capabilities, categories, file handlers, skills, enrichers, context providers, tools, resources and the shared event bus. |

## Install in your harness

See the [installation guide]({{ '/install/' | relative_url }}) for full setup, or jump to a client:

<div class="link-list">
  <a class="link-row" href="{{ '/install/#opencode' | relative_url }}">
    <span class="link-row-title">opencode</span>
    <span class="link-row-desc">opencode.jsonc / CLI</span>
  </a>
  <a class="link-row" href="{{ '/install/#claude-code' | relative_url }}">
    <span class="link-row-title">Claude Code</span>
    <span class="link-row-desc">.mcp.json / claude mcp add</span>
  </a>
  <a class="link-row" href="{{ '/install/#claude-desktop' | relative_url }}">
    <span class="link-row-title">Claude Desktop</span>
    <span class="link-row-desc">claude_desktop_config.json</span>
  </a>
  <a class="link-row" href="{{ '/install/#codex-cli' | relative_url }}">
    <span class="link-row-title">Codex CLI</span>
    <span class="link-row-desc">~/.codex/config.toml</span>
  </a>
  <a class="link-row" href="{{ '/install/#cursor' | relative_url }}">
    <span class="link-row-title">Cursor</span>
    <span class="link-row-desc">.cursor/mcp.json</span>
  </a>
  <a class="link-row" href="{{ '/install/#vs-code' | relative_url }}">
    <span class="link-row-title">VS Code</span>
    <span class="link-row-desc">.vscode/mcp.json</span>
  </a>
</div>

## Documentation

<div class="link-list">
  <a class="link-row" href="{{ '/install/' | relative_url }}">
    <span class="link-row-title">Installation</span>
    <span class="link-row-desc">Install the CLI and configure your MCP client.</span>
  </a>
  <a class="link-row" href="{{ '/getting-started/' | relative_url }}">
    <span class="link-row-title">Getting Started</span>
    <span class="link-row-desc">The CLI, the SDK and what happens at runtime.</span>
  </a>
  <a class="link-row" href="{{ '/concepts/' | relative_url }}">
    <span class="link-row-title">Core Concepts</span>
    <span class="link-row-desc">Capabilities, categories, skills, execution and enrichment.</span>
  </a>
  <a class="link-row" href="{{ '/stages/' | relative_url }}">
    <span class="link-row-title">Workflow Stages</span>
    <span class="link-row-desc">Configure research, plan, implement, validate and deliver stages.</span>
  </a>
  <a class="link-row" href="{{ '/plugins/' | relative_url }}">
    <span class="link-row-title">Building Plugins</span>
    <span class="link-row-desc">Create a plugin, add a manifest and install it locally.</span>
  </a>
  <a class="link-row" href="{{ '/plugins/recipes/' | relative_url }}">
    <span class="link-row-title">Plugin Recipes</span>
    <span class="link-row-desc">Examples for capabilities, file handlers, skills, enrichers, tools and more.</span>
  </a>
  <a class="link-row" href="{{ '/events/' | relative_url }}">
    <span class="link-row-title">Event Bus</span>
    <span class="link-row-desc">Publish and subscribe to events between the host and plugins.</span>
  </a>
</div>

## How it works

1. A user or model describes the task.
2. AIO MCP identifies relevant task categories and exposes matching capabilities and skills.
3. Deterministic capabilities run, optionally chaining other capabilities and sharing intermediate results.
4. Other plugins can enrich the result or publish events about it. The model receives structured evidence with provenance.
