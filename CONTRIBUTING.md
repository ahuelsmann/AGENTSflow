# Contributing to AGENTSflow

Thanks for your interest in improving AGENTSflow. This guide explains how outside contributions fit into the swarm's delivery workflow.

## Before you start

- Search existing issues first. For anything larger than a typo, open a [bug report](.github/ISSUE_TEMPLATE/bug_report.yml) or [feature request](.github/ISSUE_TEMPLATE/feature_request.yml) so scope and risk class can be agreed before you write code.
- Read the [workflow manifesto](manifest.md) and the [small-batch delivery guide](docs/delivery-workflow.md). They define the risk classes (`H` / `M` / `L`) and review gates that every change passes.
- Never include secrets, personal access tokens, machine names, local user paths, or session/thread IDs in code, tests, presets, or docs. Use `${ENV_VAR}` placeholders instead (see [`presets/starter.swarm.json`](presets/starter.swarm.json)).

## How changes land

AGENTSflow maintainers land verified slices directly on `main` after independent cross-family review; there are no mandatory pull-request ceremonies for the core swarm. External contributors work like this:

1. Fork the repository and create a topic branch from current `main`.
2. Keep the slice small and focused: one behavior change, with tests.
3. Open a pull request from your fork referencing the issue (`Closes #123`). The PR is the hand-off vehicle; the swarm reviews it like any internal slice.
4. Reviewers from a different model family (and the maintainer) give the verdict. Findings start a new review round until all reviewers report `PASS`.
5. The maintainer merges the verified slice into `main`. Please merge `main` into your branch rather than rebasing or force-pushing once review has started.

## Risk classes in short

| Class | Typical scope | Expectation |
| --- | --- | --- |
| `L` | Docs, tests, tooling, up to 3 non-behavioral files | Single review is enough |
| `M` | Bounded behavior change | Short design note (goal, files, approach, risks, tests) in the issue, then test-first implementation |
| `H` | Security, concurrency, persistence, wake adapters, locking | Design note approved before any code |

## Local verification

Run these from the repository root before asking for review:

```powershell
dotnet test dashboard/AGENTSflow.Dashboard.slnx -c Debug
npm --prefix dashboard/src/AGENTSflow.Dashboard.Web ci
npm --prefix dashboard/src/AGENTSflow.Dashboard.Web test -- --run
git diff --check
```

## Style

- C#: match the surrounding code style, nullable enabled, no new compiler or analyzer warnings.
- TypeScript/React: Microsoft Fluent Design 2 components and tokens for all dashboard UI.
- Markdown: relative links only, so documentation renders correctly in forks.
- Commit messages: Conventional Commits (`feat(scope): ...`, `fix(scope): ...`, `docs: ...`) referencing the issue number.

## Conduct and security

Participation is governed by the [Code of Conduct](CODE_OF_CONDUCT.md). Report vulnerabilities privately as described in [SECURITY.md](SECURITY.md), never in a public issue.

By contributing you agree that your contributions are licensed under the [MIT License](LICENSE).
