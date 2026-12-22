---
layout: page
title: Core Concepts
description: Learn the main ideas behind AIO MCP — capabilities, categories, skills, execution, enrichment and project intelligence.
permalink: /concepts/
container_class: page-narrow content
---

<p class="eyebrow">Core Concepts</p>

# The ideas behind the platform

<p class="lead">
AIO MCP is built around a small set of ideas that let independent plugins feel like one coherent product.
</p>

## Capabilities

A capability describes something the platform can accomplish — an outcome, not an implementation detail. Examples include *analyse a codebase*, *identify affected functions*, *compare datasets* or *inspect a document*. Capabilities declare metadata such as tags, task categories, input and output types, and required permissions so they can be discovered reliably.

## Task categories

Task categories are how a model finds its way. Instead of searching every available tool, it starts with the kind of task it is trying to complete — such as *code review*, *data file processing* or *project planning*. Multiple plugins can contribute to the same category, and the platform presents a single, aggregated view.

## Skills

Capabilities describe **what** the platform can do. Skills describe **how and when** to use it. Skills are loaded on demand, may depend on other skills, and keep procedural knowledge out of the conversation until it is relevant.

## File types and handlers

Plugins declare the file formats they understand — by extension, MIME type and content signature. File handling is never restricted to a fixed list: a plugin can introduce a brand-new format, and multiple plugins can contribute different handlers for the same format.

## Execution and composition

The execution engine coordinates single or multi-step work. Capabilities can call other capabilities, share intermediate results by reference, run under a timeout, report progress, be cancelled and be inspected later. Every execution has a traceable record with status, timing, permissions and a full timeline.

## Result enrichment

One of the platform's defining features: plugins can enrich results they did not produce. A security plugin, a quality plugin and a testing plugin can each add findings to the same review context. Original results are preserved, every contribution keeps its origin, and conflicting findings are shown explicitly rather than silently overwritten.

## Project intelligence

AIO MCP understands the project it is operating in: structure, languages, frameworks, dependencies, build systems, tests, version control and project conventions. That shared context is cached, incrementally updated and made available to every plugin.

## Permissions and trust

Capabilities declare the permissions they need, such as filesystem read, Git access or process execution. Global policy grants permissions, project policy can restrict them further, and plugins never receive access they did not declare. Skills from trusted plugins are clearly distinguished from untrusted content.

<div class="next-links">
  <a class="next-link" href="{{ '/getting-started/' | relative_url }}">
    <strong>Getting Started →</strong>
    <span>Install the packages and run the runtime.</span>
  </a>
  <a class="next-link" href="{{ '/plugins/' | relative_url }}">
    <strong>Plugin Guide →</strong>
    <span>Turn these concepts into your own plugin.</span>
  </a>
  <a class="next-link" href="https://www.nuget.org/packages/AIO.Core" target="_blank" rel="noopener">
    <strong>AIO.Core on NuGet →</strong>
    <span>Get the runtime package.</span>
  </a>
</div>
