---
layout: doc
title: Workflow Stages
description: Configure global and project-specific workflow stages that orchestrate what the LLM does at each phase through MCP-first instructions.
permalink: /stages/
---

# Workflow Stages

AIO MCP loads a workflow stage machine at startup and includes the active stage in the initial MCP `instructions` message. The instructions make **MCP-first orchestration the LLM's highest-priority requirement**: the LLM must consult AIO MCP at every stage and only fall back to built-in functionality when MCP does not provide the needed capability, tool, skill or handler.

## Default stages

When no stage configuration exists, AIO MCP creates a global configuration file and uses the elite-tier engineering workflow:

1. **research** — understand the goal and success criteria, inspect project context, discover relevant capabilities, skills and tools, and gather facts before changing anything.
2. **plan** — create an ordered plan of action and tell the user the plan, including options and decisions that need capturing.
3. **implement** — execute the approved plan using AIO MCP capabilities and tools first.
4. **validate** — run type checks, tests, diagnostics, builds and reviews, fixing failures before concluding.
5. **deliver** — report what changed, validation evidence, remaining risks and next steps.

## Configuration files

| Scope | Path | Purpose |
|---|---|---|
| Global | `~/.aio-mcp/stages.json` | Default stage definitions for every project. |
| Project override | `<project-root>/.aio-mcp.json` | Overrides or adds stages for one project. |

Set `AIO_MCP_STAGE_HOME` to override the global stage directory (useful for tests and isolated environments). If `~/.aio-mcp/stages.json` is absent but the existing AIO home contains `stages.json`, that file is loaded as a legacy fallback.

Both files accept JSON comments and trailing commas. A file can contain:

- a single stage object,
- an array of stage objects, or
- an object with a `stages` array.

Each stage uses this shape:

```json
{
  "stageName": "research",
  "instruction": "Research the task and required tools before acting.",
  "considerations": [
    "Restate the goal and success criteria.",
    "Use AIO-MCP to inspect context, capabilities, skills and tools."
  ]
}
```

## Merging project overrides

Project overrides merge with the global stages by `stageName` (case-insensitive):

- A matching stage replaces only the fields it supplies (`instruction` and/or `considerations`), preserving the rest of the global definition.
- A new stage name is appended to the end of the stage sequence.
- Invalid files or entries are ignored with a warning exposed in stage output; AIO MCP keeps working with the remaining stages.

## Inspecting and changing stages

The stage machine is exposed to the model through:

- **`get_stage`** — returns the active stage (`stageName`, `instruction`, `considerations`), index and navigation metadata, all configured stages, and config source/load details.
- **`set_stage`** — changes the active stage with either `{"stage": "plan"}` or `{"action": "next" | "previous" | "reset"}`.
- **`aio://stages`** — the same JSON payload as a resource.
- **Initial MCP `instructions`** and **`aio://instructions`** — include the MCP-first priority directive, the active stage instruction and considerations, the stage sequence and navigation instructions.
- **`get_platform_status`** — includes a compact `stage` summary.

Stage selection is per server session/runtime. The stage configuration is loaded once when the runtime starts.

## Example verification

Ask the model to call `get_stage` after connecting, follow the active stage, and use `set_stage` when the stage's considerations are complete. This keeps the LLM's behavior aligned with the configured engineering workflow while ensuring AIO MCP is consulted first at every phase.
