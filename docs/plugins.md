---
layout: page
title: Building Plugins
description: Create plugins for AIO MCP using the public AIO.Sdk package.
permalink: /plugins/
container_class: page-narrow content
---

<p class="eyebrow">Plugin Guide</p>

# Extend the platform with your own domain

<p class="lead">
Plugins are how AIO MCP grows. They live in their own repositories, reference the <strong>AIO.Sdk</strong> NuGet package, and contribute functionality without touching the core.
</p>

## A plugin is a class

Implement `IAioPlugin`, declare what your plugin contributes, and implement the handlers for the pieces you want to add.

```csharp
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AIO.Sdk.Categories;

public sealed class HelloPlugin : IAioPlugin
{
    public void Configure(IPluginBuilder builder)
    {
        builder
            .AddCategory(new TaskCategoryDescriptor
            {
                Id = "examples.greeting",
                Name = "Greeting",
                Description = "A tiny example domain."
            })
            .AddCapability(
                new CapabilityDescriptor
                {
                    Id = "example.greet",
                    Name = "Greet",
                    Description = "Returns a friendly greeting.",
                    Categories = ["examples.greeting"],
                    Outputs = ["greeting"]
                },
                (invocation, cancellationToken) =>
                    Task.FromResult(CapabilityResult.Ok(new
                    {
                        message = $"Hello, {invocation.GetStringArgument("name") ?? "world"}!"
                    })));
    }
}
```

## What a plugin can contribute

<div class="spec-grid">
  <article class="spec-item">
    <h3>Capabilities</h3>
    <p>Executable outcomes with rich metadata, input schemas and declared permissions.</p>
  </article>
  <article class="spec-item">
    <h3>Categories &amp; file types</h3>
    <p>New domains, file formats, content signatures and format-specific handlers.</p>
  </article>
  <article class="spec-item">
    <h3>Skills</h3>
    <p>Procedural guidance that helps models use capabilities effectively.</p>
  </article>
  <article class="spec-item">
    <h3>Enrichers &amp; context</h3>
    <p>Add findings to other plugins' results and contribute project intelligence.</p>
  </article>
</div>

## Lifecycle hooks

If your plugin needs to set up or release resources, also implement `IAioPluginLifecycle`. The runtime calls `InitializeAsync`, `ActivateAsync` and `DeactivateAsync` at the appropriate points, and isolates failures so one plugin never brings down the platform.

## Packaging and discovery

A plugin is a managed .NET DLL with an `aio.plugin.json` manifest next to it. Manifest metadata describes identity, version, SDK compatibility, dependencies, declared permissions and contributed functionality. Installed plugins are discovered from the platform's extensions directory and loaded in dependency order.

<div class="callout amber">
  <div><strong>Separate repositories:</strong> keep plugins independent. The core runtime stays domain-agnostic, and the ecosystem grows through packages that can evolve on their own schedule.</div>
</div>

<div class="next-links">
  <a class="next-link" href="{{ '/concepts/' | relative_url }}">
    <strong>Core Concepts →</strong>
    <span>Review capabilities, skills, execution and enrichment in depth.</span>
  </a>
  <a class="next-link" href="https://www.nuget.org/packages/AIO.Sdk" target="_blank" rel="noopener">
    <strong>AIO.Sdk on NuGet →</strong>
    <span>Install the public plugin contract.</span>
  </a>
  <a class="next-link" href="https://github.com/aio-mcp/aio-mcp" target="_blank" rel="noopener">
    <strong>Core Repository →</strong>
    <span>Explore the runtime and SDK source.</span>
  </a>
</div>
