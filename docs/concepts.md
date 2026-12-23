---
layout: doc
title: Core Concepts
description: Learn the main ideas behind AIO MCP — capabilities, categories, skills, execution, enrichment and project intelligence.
permalink: /concepts/
---

# Core Concepts

AIO MCP is built around a small set of ideas that let independent plugins work as one platform.

## Capabilities

A capability describes something the platform can do — an outcome, not an implementation detail. Examples include *analyse a codebase*, *identify affected functions*, *compare datasets* or *inspect a document*. Capabilities declare metadata such as tags, task categories, input and output types, and required permissions.

## Task categories

Task categories are how a model finds its way. Instead of searching every available tool, it starts with the kind of task it is trying to complete — such as *code review*, *data file processing* or *project planning*. Multiple plugins can contribute to the same category, and the platform presents one aggregated view.

## Skills

Capabilities describe **what** the platform can do. Skills describe **how and when** to use it. Skills are loaded on demand, may depend on other skills, and keep procedural knowledge out of the conversation until it is relevant.

## File types and handlers

Plugins declare the file formats they understand by extension, MIME type and content signature. File handling is not restricted to a fixed list: a plugin can add a new format, and multiple plugins can contribute different handlers for the same format.

## Execution and composition

The execution engine coordinates single or multi-step work. Capabilities can call other capabilities, share intermediate results by reference, run under a timeout, report progress, be cancelled and be inspected later. Each execution keeps a traceable record with status, timing, permissions and a timeline.

## Result enrichment

Plugins can enrich results they did not produce. For example, security, quality and testing plugins can each add findings to the same review context. Original results are preserved, each contribution keeps its origin, and conflicting findings are shown explicitly rather than overwritten.

## Event bus

Plugins can also notify each other through the shared event bus exposed by the CLI as `IPluginContext.Events`. The host publishes plugin lifecycle events, and plugins publish their own domain events — for example, Code Intelligence publishes a code generation event after modifying source. Events are notifications: enrichment and direct capability calls are used when an operation needs a result. See [Event Bus]({{ '/events/' | relative_url }}).

## Workflow stages

AIO MCP orchestrates the model's workflow through configurable stages (global `~/.aio-mcp/stages.json`, project `.aio-mcp.json`). The initial MCP instructions state the MCP-first priority and the active stage's instruction and considerations; `get_stage`, `set_stage` and `aio://stages` expose and update the stage state. See [Workflow Stages]({{ '/stages/' | relative_url }}).

## Project intelligence

AIO MCP understands the project it is operating in: structure, languages, frameworks, dependencies, build systems, tests, version control and project conventions. That context is cached, updated incrementally and shared with plugins.

## Permissions and trust

Capabilities declare the permissions they need, such as filesystem read, Git access or process execution. Global policy grants permissions, project policy can restrict them further, and plugins do not receive access they did not declare. Skills from trusted plugins are distinguished from untrusted content.

## Next steps

- [Installation]({{ '/install/' | relative_url }}) — connect AIO MCP to your MCP client.
- [Getting Started]({{ '/getting-started/' | relative_url }}) — packages and a minimal host.
- [Building Plugins]({{ '/plugins/' | relative_url }}) — use these concepts in a plugin.
- [Event Bus]({{ '/events/' | relative_url }}) — publish and subscribe to events between plugins.
