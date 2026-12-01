# ADR-0001: Sessionless Tri-Family and Smart-Council

Status — Accepted

## Context

Substantive decisions benefit from independent perspectives. Routine execution needs a direct route and works
with the same human ownership.

## Decision

Invoke Claude Opus 5.5 (P1), GPT-6.2 Sol (P2) and Gemini 4 Carbon (P3) on demand. Consult them in parallel
by default for strategy, product management, product/UI, architecture, risk and open design. Synthesize agreement
and explicit dissent. Use Solo for operational execution. `@alle` forces Council consultation and `@solo` forces
a direct response. Consult [specialists](../../agents/roles/README.md) as the task needs them.

## Consequences

The maintainer retains decision authority. Missing family input remains visible. Prompt routing leaves the
[delivery gates](0002-pr-free-worktree-slices-and-round-breaker.md) in force.
