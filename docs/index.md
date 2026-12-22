---
layout: default
title: Home
description: AIO MCP is a modular capability platform for the Model Context Protocol. Plugins contribute capabilities, knowledge and analytical engines through one coherent runtime.
permalink: /
---

<section class="hero">
  <div class="container hero-grid">
    <div>
      <p class="eyebrow">AIO MCP / Model Context Protocol</p>
      <h1><span class="gradient-text">Capability infrastructure</span> for the Model Context Protocol.</h1>
      <p class="lead">
        One coherent runtime where independent plugins contribute capabilities, procedural knowledge,
        file handlers and analytical engines — and every MCP-compatible model can use them with precision.
      </p>
      <div class="hero-actions">
        <a class="btn btn-primary" href="{{ '/getting-started/' | relative_url }}">Get started</a>
        <a class="btn btn-secondary" href="{{ '/concepts/' | relative_url }}">Explore concepts</a>
      </div>
      <div class="hero-meta" aria-label="Platform highlights">
        <span class="meta-chip"><span class="dot"></span>.NET 10</span>
        <span class="meta-chip">MCP native</span>
        <span class="meta-chip">Plugin-first</span>
        <span class="meta-chip">Deterministic</span>
      </div>
    </div>

    <div class="terminal" aria-hidden="true">
      <div class="terminal-bar">
        <span></span><span></span><span></span>
        <span class="terminal-title">aio-mcp / session</span>
      </div>
      <pre class="terminal-body"><span class="prompt">›</span> <span class="path">review my code</span>

<span class="dim"># resolving task category</span>
<span class="out">software.code-review</span>

<span class="dim"># executing deterministic capabilities</span>
<span class="out">git.get_changes</span>            <span class="dim">→ 3 changed files</span>
<span class="out">code.identify_affected</span>      <span class="dim">→ 5 symbols · 3 callers</span>
<span class="out">code.review_context</span>         <span class="dim">→ focused evidence</span>

<span class="dim"># enriching from independent plugins</span>
<span class="warn">security.added-line-findings</span>
<span class="warn">quality.added-line-findings</span>

<span class="ok">✓</span> evidence ready for the model</pre>
    </div>
  </div>
</section>

<div class="container">
  <section class="section">
    <div class="section-head">
      <p class="eyebrow">Why AIO MCP</p>
      <h2>A platform, not another tool list.</h2>
      <p>Small MCP clients gain sophisticated abilities. The model stays focused on interpretation, decisions and judgement.</p>
    </div>

    <div class="feature-grid">
      <article class="feature-cell">
        <span class="feature-index">01 / DISCOVERY</span>
        <h3>Progressive discovery</h3>
        <p>Models see compact summaries first and pull detailed schemas only when a capability is actually needed.</p>
      </article>
      <article class="feature-cell">
        <span class="feature-index">02 / EXECUTION</span>
        <h3>Deterministic by design</h3>
        <p>Parsing, diffing, hashing, calculations and analysis run in specialised engines — never guessed by the model.</p>
      </article>
      <article class="feature-cell">
        <span class="feature-index">03 / COMPOSITION</span>
        <h3>Capabilities that chain</h3>
        <p>Work from different plugins composes through a shared execution context and reusable intermediate results.</p>
      </article>
      <article class="feature-cell">
        <span class="feature-index">04 / ENRICHMENT</span>
        <h3>Results that keep improving</h3>
        <p>Independent plugins add findings to results they did not produce. Provenance is preserved and conflicts stay visible.</p>
      </article>
      <article class="feature-cell">
        <span class="feature-index">05 / CONTEXT</span>
        <h3>Project-aware</h3>
        <p>Structure, languages, dependencies, tests and conventions are understood once and shared across every task.</p>
      </article>
      <article class="feature-cell">
        <span class="feature-index">06 / EXTENSIBILITY</span>
        <h3>Any domain, one core</h3>
        <p>Software, data, documents, research, mathematics, CAD — new domains arrive as plugins, never core changes.</p>
      </article>
    </div>
  </section>

  <section class="section">
    <div class="section-head">
      <p class="eyebrow">From intent to evidence</p>
      <h2>Four movements, one quiet flow.</h2>
    </div>

    <div class="step-grid">
      <article class="step">
        <span class="step-num">1</span>
        <h3>Describe the objective</h3>
        <p>The user or model explains the outcome in natural language. No tool names required.</p>
      </article>
      <article class="step">
        <span class="step-num">2</span>
        <h3>Discover what matters</h3>
        <p>AIO MCP resolves relevant task categories and surfaces only the matching capabilities and skills.</p>
      </article>
      <article class="step">
        <span class="step-num">3</span>
        <h3>Compose and execute</h3>
        <p>Specialised engines cooperate through a shared execution context, safely and deterministically.</p>
      </article>
      <article class="step">
        <span class="step-num">4</span>
        <h3>Receive structured evidence</h3>
        <p>Results arrive with traceable enrichments, clear provenance and references for large artefacts.</p>
      </article>
    </div>
  </section>

  <section class="section">
    <div class="section-head">
      <p class="eyebrow">Built for every domain</p>
      <h2>The core stays small. The ecosystem grows.</h2>
      <p>Plugins live in their own repositories and introduce entirely new fields of work without touching the runtime.</p>
    </div>
    <div class="pill-row">
      <span class="pill">software engineering</span>
      <span class="pill">code review</span>
      <span class="pill">data analysis</span>
      <span class="pill">machine learning</span>
      <span class="pill">documents</span>
      <span class="pill">research</span>
      <span class="pill">project management</span>
      <span class="pill">mathematics</span>
      <span class="pill">physics</span>
      <span class="pill">CAD &amp; geometry</span>
      <span class="pill">workflow automation</span>
    </div>
  </section>

  <section class="cta-band">
    <div>
      <h2>Build with capabilities, not tool sprawl.</h2>
      <p>Install the runtime and plugin SDK from NuGet, then shape the ecosystem from your own repository.</p>
    </div>
    <div class="hero-actions">
      <a class="btn btn-primary" href="{{ '/getting-started/' | relative_url }}">Getting Started</a>
      <a class="btn btn-secondary" href="{{ '/plugins/' | relative_url }}">Plugin Guide</a>
    </div>
  </section>
</div>
