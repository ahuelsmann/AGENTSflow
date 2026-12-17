# ADR-0002: PR-free worktree slices and round breaker

Status — Accepted

## Context

Concurrent writers need disjoint ownership and a bounded review process for small changes landing on shared `main`.

## Decision

Use one writer, one isolated worktree and workspace-scoped SwarmBus path locks per slice. The COO fast-forwards
`main` to the verified task head after validation and review. Use Plan → Implement → Review · Round N with
writer-seat evidence and independent `PASS` from all eligible non-writing Frontier families for H/M work and Release,
OSS, Security and Legal gates (and full 3-family `PASS` across holistic system audits). Eligible Class L changes use
an independent fast-path check.

## Consequences

Review covers the recorded head and base or artifact revision. Stop automated looping and escalate to the
maintainer after three review rounds without convergence or two failed fix attempts on the same finding,
whichever happens first. The handoff includes evidence, attempted fixes and pending decisions.
