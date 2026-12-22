---
layout: default
title: Core Concepts
description: Learn the main ideas behind AIO MCP — capabilities, categories, skills, execution, enrichment and project intelligence.
permalink: /concepts/
---

<div class="container page page-narrow content">
  <p class="eyebrow">Core Concepts</p>
  <h1>The ideas behind the platform</h1>
  <p class="lead">
    AIO MCP is built around a small set of ideas that let independent plugins feel like one coherent product.
  </p>

  <h2>Capabilities</h2>
  <p>
    A capability describes something the platform can accomplish — an outcome, not an implementation detail.
    Examples include <em>analyse a codebase</em>, <em>identify affected functions</em>, <em>compare datasets</em> or
    <em>inspect a document</em>. Capabilities declare metadata such as tags, task categories, input and output types,
    and required permissions so they can be discovered reliably.
  </p>

  <h2>Task categories</h2>
  <p>
    Task categories are how a model finds its way. Instead of searching every available tool, it starts with the kind
    of task it is trying to complete — such as <em>code review</em>, <em>data file processing</em> or
    <em>project planning</em>. Multiple plugins can contribute to the same category, and the platform presents a
    single, aggregated view.
  </p>

  <h2>Skills</h2>
  <p>
    Capabilities describe <strong>what</strong> the platform can do. Skills describe <strong>how and when</strong> to use it.
    Skills are loaded on demand, may depend on other skills, and keep procedural knowledge out of the conversation until
    it is relevant.
  </p>

  <h2>File types and handlers</h2>
  <p>
    Plugins declare the file formats they understand — by extension, MIME type and content signature. File handling is
    never restricted to a fixed list: a plugin can introduce a brand-new format, and multiple plugins can contribute
    different handlers for the same format.
  </p>

  <h2>Execution and composition</h2>
  <p>
    The execution engine coordinates single or multi-step work. Capabilities can call other capabilities, share
    intermediate results by reference, run under a timeout, report progress, be cancelled and be inspected later.
    Every execution has a traceable record with status, timing, permissions and a full timeline.
  </p>

  <h2>Result enrichment</h2>
  <p>
    One of the platform's defining features: plugins can enrich results they did not produce. A security plugin,
    a quality plugin and a testing plugin can each add findings to the same review context. Original results are
    preserved, every contribution keeps its origin, and conflicting findings are shown explicitly rather than silently
    overwritten.
  </p>

  <h2>Project intelligence</h2>
  <p>
    AIO MCP understands the project it is operating in: structure, languages, frameworks, dependencies, build systems,
    tests, version control and project conventions. That shared context is cached, incrementally updated and made
    available to every plugin.
  </p>

  <h2>Permissions and trust</h2>
  <p>
    Capabilities declare the permissions they need, such as filesystem read, Git access or process execution.
    Global policy grants permissions, project policy can restrict them further, and plugins never receive access
    they did not declare. Skills from trusted plugins are clearly distinguished from untrusted content.
  </p>

  <div class="next-links">
    <a class="next-link" href="{{ '/getting-started/' | relative_url }}">
      <strong>Getting Started →</strong>
      <span>Install the packages and run the runtime.</span>
    </a>
    <a class="next-link" href="{{ '/plugins/' | relative_url }}">
      <strong>Plugin Guide →</strong>
      <span>Turn these concepts into your own plugin.</span>
    </a>
    <a class="next-link" href="https://aio-mcp.github.io/aio-mcp/" target="_blank" rel="noopener">
      <strong>API Reference →</strong>
      <span>Generated XML documentation is included in the packages.</span>
    </a>
  </div>
</div>
