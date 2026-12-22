---
layout: doc
title: Installing Plugins
description: Install AIO MCP plugins from NuGet, Git or GitHub repositories, or local build output, and test plugins with development mode.
permalink: /plugins/install/
---

# Installing Plugins

AIO MCP plugins are .NET class libraries that reference `AIO.Sdk` and ship with an `aio.plugin.json` manifest. Installing a plugin copies its manifest and compiled payload into `~/.aiomcp/extensions/{plugin-id}/{version}/`, where the CLI discovers and loads it on startup.

This guide covers installing plugins from NuGet, Git repositories, GitHub, and local build output, plus the development workflow for testing a plugin without installing it. For authoring your own plugin, see [Building Plugins]({{ '/plugins/' | relative_url }}).

## Prerequisites

- The `aio-mcp` CLI installed globally or through a local tool manifest. See [Installation]({{ '/install/' | relative_url }}).
- A plugin built for `net10.0` that targets a compatible AIO SDK major version (currently `1.x`).
- A plugin payload containing `aio.plugin.json` next to its entry assembly, or a repository/package that resolves to one.

## Install from NuGet

NuGet references use the `nuget:` prefix:

```bash
aio-mcp install nuget:<package-id>[@version] [--grant] [--trust]
```

Examples:

```bash
# Install the latest available version
aio-mcp install nuget:Acme.Tools

# Install a specific version
aio-mcp install nuget:Acme.Tools@1.2.0

# Grant declared permissions and trust the plugin's skills
aio-mcp install nuget:Acme.Tools@1.2.0 --grant --trust
```

The package must contain the plugin manifest (`aio.plugin.json`) and the compiled entry assembly in the layout expected by the plugin loader. NuGet package dependencies are resolved and copied into the installed plugin payload automatically. Pin an explicit version in shared projects and MCP client configurations for reproducible setups.

## Install from Git or GitHub

Git references use `github:` for GitHub shorthand and `git:` for full repository URLs:

```bash
aio-mcp install github:<owner>/<repo>[@ref] [#subdirectory] [--grant] [--trust]
aio-mcp install git:<repository-url>[@ref] [#subdirectory] [--grant] [--trust]
```

Examples:

```bash
aio-mcp install github:acme/aio-tools@main --grant --trust
aio-mcp install github:acme/aio-tools@v1.2.0 --grant --trust
aio-mcp install git:https://github.com/acme/aio-tools.git@main --grant --trust

# Install a plugin that lives inside a subdirectory of a repository
aio-mcp install github:acme/aio-plugins@main#plugins/code-intelligence --grant --trust
```

Use a tag or commit SHA for reproducible installs. The fragment after `#` selects a plugin subdirectory when the repository contains more than one plugin.

## Install from local build output or a cloned repository

If you have cloned a plugin repository or built it yourself, install the build output directory or the manifest directly:

```bash
git clone https://github.com/acme/aio-tools.git
cd aio-tools
dotnet build -c Release
aio-mcp install ./bin/Release/net10.0 --grant --trust
```

You can also point at the manifest file explicitly:

```bash
aio-mcp install ./bin/Release/net10.0/aio.plugin.json --grant --trust
```

An absolute path or `local:` reference works too:

```bash
aio-mcp install local:/absolute/path/to/aio-tools/bin/Release/net10.0 --grant --trust
```

The install directory must contain exactly one `*.plugin.json` manifest and its referenced entry assembly. The installer copies the complete payload, excluding host-shared assemblies such as `AIO.Sdk.dll` and `AIO.Core.dll`; the host supplies those at runtime.

Installing a plugin with the same identifier replaces the previously installed version.

## Permissions and trust

Plugins declare required permissions in `aio.plugin.json`, such as `FileSystemRead`, `FileSystemWrite`, `NetworkAccess`, or `ProcessExecution`.

- `--grant` grants the plugin every permission declared in its manifest.
- Without `--grant`, only permissions already allowed by the global/project policy are available; operations requiring other permissions fail with `permission_denied`.
- `--trust` marks the plugin and its skills as trusted. Without it, skill instructions are returned with an untrusted-content warning.

Only install and trust plugins you have reviewed. Plugins run in-process with the host and can exercise every permission granted to them.

Example global permissions live in `~/.aiomcp/config.json`. Use `--home <dir>` to target a different AIO MCP home directory for tests or isolated environments:

```bash
aio-mcp install ./bin/Release/net10.0 --home /tmp/aio-home --grant --trust
```

## What installation does

1. Reads and validates `aio.plugin.json` and the entry assembly.
2. Copies the payload into `~/.aiomcp/extensions/{plugin-id}/{version}/`.
3. Optionally updates permission grants and the trusted-plugin list.
4. Records the installed plugin so the runtime can discover it on the next start.

Plugin-owned persistent data lives separately under `~/.aiomcp/plugins/{plugin-id}/`.

## Verify the installation

Restart the MCP client or reconnect the `aio-mcp` server, then inspect the plugin from the model side using the plugin id:

```json
{ "plugin_id": "aio.code-intelligence" }
```

You can also check `get_platform_status` for plugin counts, states, and diagnostics, or use `get_plugin_information` with the specific `plugin_id`. Plugin capabilities and skills are discovered surgically through `search_capabilities` and `search_skills` using tags, queries, categories, capabilities, or file types.

A successful CLI install prints the plugin id, installation location, declared permissions, and trust state.

## Update or reinstall

Run the same `install` command with the new version, tag, commit, or local build output. The installer removes the previous installation for that plugin id before copying the new payload. Keep permissions and trust flags consistent with the update.

## Uninstall

Remove the plugin directory and restart the server:

```bash
rm -rf ~/.aiomcp/extensions/{plugin-id}
```

Then remove any permission grants or trust entries for that plugin from `~/.aiomcp/config.json` if you no longer want it remembered.

## Develop and test a plugin without installing

Use development mode to load a local plugin directly from its project or build output. Development plugins are not copied to `~/.aiomcp/extensions/` and take precedence over installed plugins with the same identifier.

From the plugin project directory:

```bash
# List compact capabilities/tools with their tags
aio-mcp --dev list-actions

# Narrow the list by tag
aio-mcp --dev list-actions --tag file.parse

# Include full input schemas only when needed
aio-mcp --dev list-actions --tag file.parse --full

# Inspect capabilities only
aio-mcp --dev list-capabilities --tag file.read

# Invoke a capability id or MCP tool name with JSON arguments
aio-mcp --dev call-action codeintelligence.file.tokens '{"path":"README.md"}'

# Execute a capability through the host execution pipeline
aio-mcp --dev call-capability codeintelligence.file.tokens '{"path":"README.md"}'

# Start the MCP server with the current directory loaded as a plugin
aio-mcp --dev serve
```

`--this` is an alias for `--dev`. To point at a specific local plugin path instead of the current directory:

```bash
aio-mcp dev ./path/to/plugin/Source --project ./sample-project
aio-mcp serve --plugin ./path/to/plugin/Source
```

The plugin path may be a `*.plugin.json` manifest, a build output directory, or a plugin project directory (development discovery checks the project's build output first). Use `--plugin` on `serve` as needed for multiple local plugins.

## Troubleshooting

- **`manifest_invalid`** — the manifest is missing, malformed, or its `entryAssembly` is not next to the manifest. Rebuild and install the build output directory.
- **`plugin_not_found`** — the plugin id is not installed or discovered; check the manifest `id` and restart the server.
- **SDK compatibility failure** — the manifest `sdkVersion` must share the host's major SDK version and be no newer than the host SDK.
- **`permission_denied`** — reinstall with `--grant` or add the declared permissions to policy configuration.
- **Plugin failed to load** — inspect the failure with `get_plugin_information` using the plugin id, check `~/.aiomcp/logs/aio.log`, or run a dev command such as `aio-mcp --dev list-actions` to see diagnostics.
