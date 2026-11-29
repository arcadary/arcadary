# Arcadary development

This checkout contains the initial C# core and headless test suite. The Godot .NET project is planned. See the [architecture decisions](decisions/).

## Layout

- [`core/`](../core/) owns SHA-1 identification, the libretro host, saves, resume state, configuration, and conditional service lookups. Core tests run headlessly.
- [`client/`](../client/) owns the Godot project, screens, controller navigation, and shader. It calls one narrow interface into the core.
- [`tools/`](../tools/) holds local tooling. The Bench harness is a candidate for review and reuse.
- [`docs/`](./) holds decisions, [spike reuse notes](reference-reuse.md), and [wireframes](wireframes/).

The service is maintained in `arcadary/service`. The spike repository is a read-only reference.

## Local tasks

| Task | Behavior at bootstrap |
| --- | --- |
| `mise run check` | Checks the launch script and the architecture rules in `AGENTS.md` (`tools/check-architecture.sh`), then runs the headless core tests. |
| `mise run test` | Runs the headless C# core tests with `dotnet test`. |
| `mise run run` | Starts the Godot client with isolated data under `build/run-data/` once `client/project.godot` and a `godot` or `Godot` executable are available. Set `GODOT_BIN` to select an installed executable. |

Codex and Claude project configuration point to the existing `arcadary-corpus` workspace through the installed `ub` command. Use your existing Uberblick sign-in. The repository contains the workspace address and ID only.

Arcadary is licensed under GPL-3.0. See [LICENSE](../LICENSE).

See [Pull request review](review-workflow.md) for the interactive handoff and launcher setup.
