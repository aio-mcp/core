---
layout: default
title: Getting Started
description: Install AIO MCP packages and take your first steps with the runtime and plugin SDK.
permalink: /getting-started/
---

<div class="container page page-narrow content">
  <p class="eyebrow">Getting Started</p>
  <h1>Start building with AIO MCP</h1>
  <p class="lead">
    AIO MCP is distributed as two focused NuGet packages. Pick the one that matches what you are building —
    or use both together.
  </p>

  <h2>1. Install the packages</h2>
  <p><strong>AIO.Core</strong> is the runtime that powers capability discovery, execution, enrichment, project intelligence and MCP handling.</p>

  ```bash
  dotnet add package AIO.Core
  ```

  <p><strong>AIO.Sdk</strong> is the public contract for building plugins. Add it to any plugin repository.</p>

  ```bash
  dotnet add package AIO.Sdk
  ```

  <div class="callout">
    <div>
      Both packages target <strong>.NET 10</strong>. The SDK package is what third-party plugins compile against;
      the Core package brings the full runtime.
    </div>
  </div>

  <h2>2. Understand the pieces</h2>
  <ul>
    <li><strong>Capabilities</strong> describe outcomes the platform can accomplish, such as analysing changes or inspecting a document.</li>
    <li><strong>Task categories</strong> group capabilities and skills around the kind of objective a user has.</li>
    <li><strong>Skills</strong> provide procedural guidance that helps a model use capabilities well.</li>
    <li><strong>Plugins</strong> contribute capabilities, categories, file handlers, skills, enrichers and more — each in its own repository.</li>
  </ul>

  <h2>3. A minimal runtime</h2>
  <p>The runtime is a library. A host creates it for a project directory and exposes it over MCP:</p>

  ```csharp
  using AIO.Core;
  using AIO.Core.Mcp;

  var runtime = await AioRuntime.CreateAsync(Environment.CurrentDirectory);
  var server = new McpServer(runtime);

  await server.RunAsync(Console.In, Console.Out);

  await runtime.ShutdownAsync();
  ```

  <p>
    From there, any MCP-compatible client can initialise a session, discover capabilities and
    execute them through the compact core tool surface.
  </p>

  <h2>4. Keep exploring</h2>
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
</div>
