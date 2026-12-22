---
layout: page
title: Getting Started
description: Install AIO MCP packages and take your first steps with the runtime and plugin SDK.
permalink: /getting-started/
container_class: page-narrow content
---

<p class="eyebrow">Getting Started</p>

# Start building with AIO MCP

<p class="lead">
AIO MCP is distributed as two focused NuGet packages. Pick the one that matches what you are building — or use both together.
</p>

## 1. Install the packages

**AIO.Core** is the runtime that powers capability discovery, execution, enrichment, project intelligence and MCP handling.

```bash
dotnet add package AIO.Core
```

**AIO.Sdk** is the public contract for building plugins. Add it to any plugin repository.

```bash
dotnet add package AIO.Sdk
```

<div class="callout">
  <div>Both packages target <strong>.NET 10</strong>. The SDK package is what third-party plugins compile against; the Core package brings the full runtime.</div>
</div>

## 2. Understand the pieces

- **Capabilities** describe outcomes the platform can accomplish, such as analysing changes or inspecting a document.
- **Task categories** group capabilities and skills around the kind of objective a user has.
- **Skills** provide procedural guidance that helps a model use capabilities well.
- **Plugins** contribute capabilities, categories, file handlers, skills, enrichers and more — each in its own repository.

## 3. A minimal runtime

The runtime is a library. A host creates it for a project directory and exposes it over MCP:

```csharp
using AIO.Core;
using AIO.Core.Mcp;

var runtime = await AioRuntime.CreateAsync(Environment.CurrentDirectory);
var server = new McpServer(runtime);

await server.RunAsync(Console.In, Console.Out);

await runtime.ShutdownAsync();
```

From there, any MCP-compatible client can initialise a session, discover capabilities and execute them through the compact core tool surface.

## 4. Keep exploring

<div class="next-links">
  <a class="next-link" href="{{ '/concepts/' | relative_url }}">
    <strong>Core Concepts →</strong>
    <span>Capabilities, categories, skills, execution and enrichment.</span>
  </a>
  <a class="next-link" href="{{ '/plugins/' | relative_url }}">
    <strong>Plugin Guide →</strong>
    <span>Create your first plugin with AIO.Sdk.</span>
  </a>
  <a class="next-link" href="https://github.com/aio-mcp/aio-mcp" target="_blank" rel="noopener">
    <strong>Source Code →</strong>
    <span>Browse the runtime and SDK on GitHub.</span>
  </a>
</div>
