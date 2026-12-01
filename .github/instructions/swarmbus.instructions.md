---
description: 'SQLite concurrency, workspace identity and fenced coordination.'
applyTo: 'dashboard/src/AGENTSflow.SwarmBus.*/**,dashboard/tests/AGENTSflow.SwarmBus.Tests/**,src/AGENTSflow.SwarmBus.*/**,tests/AGENTSflow.SwarmBus.Tests/**'
---

# SwarmBus

- Preserve SQLite WAL mode and keep write transactions short. Make read-check-write operations atomic and
  keep subprocess calls or network I/O outside transactions. Handle SQLite contention with bounded retries.
- Canonicalize aliases using Core's `WorkspaceIdAliases` at entry, before lookups or writes. Scope rows,
  deduplication and leases by the canonical workspace ID. Preserve legacy alias behavior through migrations.
- Fence lease-authorized updates and releases with the expected owner and current lease token or generation
  defined by the contract. Reject expired leases and stale writers atomically, including after reacquisition.
- Use injected `TimeProvider` for UTC timestamps, deadlines and lease expiry. Cover races and clock boundaries
  with deterministic tests. [Testing instructions](testing.instructions.md)
