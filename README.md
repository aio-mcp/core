<div align="center">

<img src="https://raw.githubusercontent.com/aio-mcp/aio-mcp/main/docs/assets/images/logo.svg" width="460" alt="AIO MCP" />

### All-in-One Model Context Protocol Platform

**Give any MCP-compatible model a universe of capabilities — without drowning it in tools.**

[![Build](https://github.com/aio-mcp/aio-mcp/actions/workflows/ci.yml/badge.svg)](https://github.com/aio-mcp/aio-mcp/actions/workflows/ci.yml)
[![NuGet AIO.Core](https://img.shields.io/nuget/v/AIO.Core?label=AIO.Core&logo=nuget&color=004880)](https://www.nuget.org/packages/AIO.Core)
[![NuGet AIO.Sdk](https://img.shields.io/nuget/v/AIO.Sdk?label=AIO.Sdk&logo=nuget&color=004880)](https://www.nuget.org/packages/AIO.Sdk)
[![Downloads](https://img.shields.io/nuget/dt/AIO.Core?label=downloads&logo=nuget&color=004880)](https://www.nuget.org/packages/AIO.Core)
[![Docs](https://img.shields.io/badge/docs-aio--mcp.github.io-0f766e?logo=readthedocs&logoColor=white)](https://aio-mcp.github.io/aio-mcp/)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![MCP](https://img.shields.io/badge/protocol-MCP-6d28d9)](https://modelcontextprotocol.io/)
[![PRs Welcome](https://img.shields.io/badge/PRs-welcome-brightgreen.svg)](https://github.com/aio-mcp/aio-mcp/pulls)

[Documentation](https://aio-mcp.github.io/aio-mcp/) · [Getting Started](https://aio-mcp.github.io/aio-mcp/getting-started/) · [Plugin Guide](https://aio-mcp.github.io/aio-mcp/plugins/)

</div>

---

## What is AIO MCP?

**AIO MCP** is a modular capability platform for the **Model Context Protocol**.

Instead of exposing a giant list of one-off tools, AIO MCP lets independently built plugins contribute rich capabilities, domain knowledge, file handlers and analytical engines through one coherent runtime. A model describes what it wants to achieve, discovers only the capabilities that matter, and receives structured, traceable evidence back.

The result is a platform that grows with every plugin — and makes even modest models dramatically more capable.

> **The model brings intent and judgement. AIO MCP brings capabilities, context and evidence.**

## Why it feels different

| | |
|---|---|
| 🔎 **Progressive discovery** | Models see compact summaries first and request full detail only when needed. No more overwhelming tool lists. |
| ⚙️ **Deterministic execution** | Parsing, diffing, hashing, calculations and analysis run in specialised engines — not in the model's head. |
| 🧩 **Composable by design** | Capabilities from different plugins chain together through a shared execution context and reusable intermediate results. |
| ✨ **Results that get richer** | Independent plugins can enrich the output of other plugins, with every contribution clearly attributed and conflicts surfaced explicitly. |
| 🗂️ **Project-aware** | AIO MCP understands the project it is working in — its structure, languages, dependencies, tests, conventions and changes. |
| 🪶 **Context-efficient** | Large results are kept by reference, discovery is paginated, and skills load only when relevant. |
| 🔐 **Safe by default** | Explicit permissions, trusted publishing of extensions, and isolated plugin storage keep the platform predictable. |
| 🌍 **Not just for code** | Software engineering, data science, documents, research, project management, mathematics, CAD — new domains need no core changes. |

## A glimpse of the experience

```
You:    "Review my code."

AIO MCP discovers  →  Git changes
                      changed symbols & affected callers
                      focused surrounding context
                      security & quality findings from other plugins
                      the right review skill

Model:  Reads the evidence, applies judgement, and writes a clear review.
```

## What's in this repository

| Package | What it gives you |
|---|---|
| **AIO.Core** | The runtime that powers the platform: configuration and storage, plugin lifecycle, capability discovery, execution orchestration, enrichment, project intelligence and MCP handling. |
| **AIO.Sdk** | The public contract for building plugins: capabilities, categories, file handlers, skills, enrichers, context providers, tools and resources. |

> **Plugins live in their own repositories.** The core stays small and stable while the ecosystem grows independently.

## Built for every domain

`Software engineering` · `Code review` · `Data analysis` · `Machine learning` · `Documents` · `Research` · `Project management` · `Mathematics` · `Physics` · `CAD & geometry` · `Workflow automation`

## Getting started

Install the runtime and/or the plugin SDK from NuGet:

```bash
# The AIO MCP runtime
dotnet add package AIO.Core

# Build your own plugin
dotnet add package AIO.Sdk
```

Then head to the **[documentation](https://aio-mcp.github.io/aio-mcp/)** to explore the concepts, start building, or write your first plugin.

## Documentation

- **[Getting Started](https://aio-mcp.github.io/aio-mcp/getting-started/)** — packages, setup and your first steps
- **[Core Concepts](https://aio-mcp.github.io/aio-mcp/concepts/)** — capabilities, skills, execution, enrichment and more
- **[Building Plugins](https://aio-mcp.github.io/aio-mcp/plugins/)** — extend the platform with your own domain

## Contributing

Ideas, issues and pull requests are welcome. New functionality should generally arrive as a plugin in its own repository; changes here should keep the core runtime and SDK clean, stable and domain-agnostic.

<div align="center">

**Built with .NET 10 · MCP ready · Extensible by design**

</div>
