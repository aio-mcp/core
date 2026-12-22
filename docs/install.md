---
layout: doc
title: Installation
description: Install the aio-mcp CLI and configure it in opencode, Claude Code, Claude Desktop, Codex CLI, Cursor and VS Code.
permalink: /install/
---

# Installation

AIO MCP is distributed as two NuGet packages:

- **`AIO.Core`** — the `aio-mcp` command-line tool. It runs the MCP server over stdio.
- **`AIO.Sdk`** — the library plugin authors reference to build plugins.

## Install the CLI

Install the tool globally with the .NET SDK:

```bash
dotnet tool install --global AIO.Core
```

Check that it is available:

```bash
aio-mcp --version
```

The `aio-mcp` command starts an MCP server over stdio and uses the current working directory as the project root. Two optional flags are available:

```bash
aio-mcp --project /path/to/project --home /path/to/aio-home
```

`--project` overrides the project directory. `--home` overrides `~/.aiomcp`, where plugins, configuration and state are stored.

<div class="callout">
  <p>Using a local tool manifest instead of a global install? Run <code>dotnet tool install AIO.Core</code>, then use <code>dotnet tool run aio-mcp</code> as the command in the client configurations below.</p>
</div>

## opencode

Recent opencode versions (V2) place servers under `mcp.servers`. Add the server with the CLI:

```bash
opencode mcp add aio-mcp -- aio-mcp
```

Or edit `opencode.jsonc` in your project (or `~/.config/opencode/opencode.jsonc` globally):

```jsonc
{
  "$schema": "https://opencode.ai/config.json",
  "mcp": {
    "servers": {
      "aio-mcp": {
        "type": "local",
        "command": ["aio-mcp"]
      }
    }
  }
}
```

Check the connection:

```bash
opencode mcp list
```

Older opencode releases placed server names directly under `mcp` instead of `mcp.servers`. Use the CLI command above if you are unsure which format your version expects.

## Claude Code

Add the server with the CLI:

```bash
claude mcp add aio-mcp -- aio-mcp
```

To share the configuration with a project, use project scope:

```bash
claude mcp add --scope project aio-mcp -- aio-mcp
```

Or commit a `.mcp.json` file at the project root:

```json
{
  "mcpServers": {
    "aio-mcp": {
      "command": "aio-mcp",
      "args": []
    }
  }
}
```

Verify with `claude mcp list`, or run `/mcp` inside Claude Code.

## Claude Desktop

Edit the Claude Desktop configuration file:

- macOS: `~/Library/Application Support/Claude/claude_desktop_config.json`
- Windows: `%APPDATA%\Claude\claude_desktop_config.json`

```json
{
  "mcpServers": {
    "aio-mcp": {
      "command": "aio-mcp",
      "args": []
    }
  }
}
```

Restart Claude Desktop after saving the file.

## Codex CLI

Edit `~/.codex/config.toml` for a global server, or `.codex/config.toml` in a trusted project:

```toml
[mcp_servers.aio-mcp]
command = "aio-mcp"
args = []
```

Restart Codex after changing the configuration.

## Cursor

Create `.cursor/mcp.json` in your project, or `~/.cursor/mcp.json` globally:

```json
{
  "mcpServers": {
    "aio-mcp": {
      "command": "aio-mcp",
      "args": []
    }
  }
}
```

Reload the server from Cursor's MCP settings after saving.

## VS Code

Create `.vscode/mcp.json` in your workspace:

```json
{
  "servers": {
    "aio-mcp": {
      "type": "stdio",
      "command": "aio-mcp",
      "args": []
    }
  }
}
```

Start the server from the MCP view in VS Code (or restart the window).

## Other stdio clients

Any MCP client that accepts a `command` and `args` pair can launch the CLI the same way. Most use the `mcpServers` shape shown in the Claude Code, Claude Desktop and Cursor sections.

## Installing plugins

Plugins can be installed from NuGet, Git/GitHub repositories, or local build output with the CLI:

```bash
aio-mcp install ./path/to/plugin-output --grant --trust
aio-mcp install nuget:Acme.Tools@1.2.0 --grant --trust
aio-mcp install github:acme/aio-tools@v1.2.0 --grant --trust
```

- `--grant` grants the permissions declared in the plugin manifest.
- `--trust` marks the plugin and its skills as trusted.
- Without `--grant`, only permissions already granted by global policy are available to the plugin.

See [Installing Plugins]({{ '/plugins/install/' | relative_url }}) for package/repository references, verification, updating, uninstalling, and development mode. See [Building Plugins]({{ '/plugins/' | relative_url }}) for how to create a plugin.
