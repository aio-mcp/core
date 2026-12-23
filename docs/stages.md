---
layout: doc
title: Workflow Stages
description: Configure global and project-specific workflow stages that orchestrate what the LLM does at each phase through MCP-first instructions.
permalink: /stages/
---

# Workflow Stages

AIO MCP loads a workflow stage machine at startup and includes the active stage in the initial MCP `instructions` message. The instructions establish a mandatory lifecycle contract: **AIO MCP coordinates the software development lifecycle, CodeIntelligence (`aio.code-intelligence`) owns coding-project identification and code changes, skills provide mandatory specialist guidance, and the LLM reasons, decides and executes inside the gated workflow**. The LLM must consult AIO MCP throughout the task and only fall back to built-in functionality for builds/tests/scripts or after MCP confirms no suitable capability exists.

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

- **`get_stage`** — returns the active stage (`stageName`, `instruction`, `considerations`), index and navigation metadata, all configured stages, config source/load details and the `workflow` gate status (`missingRequirements`, stack, skill and check-in evidence).
- **`check_in`** — mandatory coordination evidence for the current stage (`summary` required, optional `event` and `details`). Use it at task start, stack identification, skill discovery/loading, research/plan completion, implementation start, unexpected dependencies, scope changes, errors, verification and task completion.
- **`set_stage`** — requests a transition with `{"stage": "plan"}` or `{"action": "next" | "previous" | "reset"}`. AIO MCP validates the transition: forward skipping is blocked (`stage_skip_blocked`), and advancing `next` requires every current-stage gate to be satisfied (`stage_requirements_unmet`).
- **`aio://stages`** and **`aio://workflow`** — the stage payload and authoritative workflow/gate state as resources.
- **Initial MCP `instructions`** and **`aio://instructions`** — include the mandatory lifecycle contract, the active stage instruction and considerations, technology stack, gate status and navigation instructions.
- **`get_platform_status`** — includes compact `stage` and full `workflow` summaries.

Stage selection is per server session/runtime. The stage configuration is loaded once when the runtime starts.

## Mandatory workflow gates

For coding tasks, AIO MCP enforces these gates before work can advance or modify code:

1. **Task preparation** — `prepare_task` creates a traceable task, establishes actual project context and ranks capabilities/skills. New/empty projects may pass an explicit `stack` (languages, frameworks, build systems, runtimes/SDKs).
2. **Technology stack identification** — the actual primary/secondary languages, extensions, frameworks, runtime/SDK versions, build systems and project conventions are derived from `get_project_context` and the `codeintelligence.project.profile` context provider; they are never inferred from wording alone.
3. **Mandatory skill discovery and loading** — research requires `search_skills` and loading at least two relevant skills when available (or all available when fewer), including at least one skill covering every detected language. Additional skills are loaded when requirements emerge.
4. **Current-stage check-in** — every forward transition requires a `check_in` recorded for the current stage; skills, stack and context evidence must remain satisfied.
5. **Mutation authorization** — capabilities tagged `code.edit` or `file.write` (including `codeintelligence.code.edit`) are blocked during research and planning (`workflow_stage_blocked`) and require a prepared task. `prepare_task` always starts a fresh lifecycle at the first stage, so a new task cannot inherit implementation authority.
6. **Fallback exception** — generic shell/file tools are reserved for builds/tests/scripts or when no suitable AIO MCP capability exists; the limitation must be recorded with `check_in` and the task remains inside the AIO MCP workflow.

## Example verification

Ask the model to call `get_stage` after connecting, follow the active stage, and use `set_stage` when the stage's considerations are complete. This keeps the LLM's behavior aligned with the configured engineering workflow while ensuring AIO MCP is consulted first at every phase.
