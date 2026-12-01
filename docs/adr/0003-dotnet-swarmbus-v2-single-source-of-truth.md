# ADR-0003: .NET SwarmBus v2.2 as the single source of truth

Status — Accepted

## Context

Multiple runtime writers can diverge on workspace identity, lock ownership and delivery state. Dashboard views
also need a stable read boundary.

## Decision

The .NET SwarmBus v2.2 Core owns persistence and mutations. MCP and CLI are adapters over Core. The
loopback dashboard consumes read-only projections. Canonicalize workspace IDs before state access, use SQLite WAL
and transactions for concurrent changes, and fence lease-dependent writes against stale owners.

## Consequences

Clients fail closed when the authoritative bus is unavailable. Legacy data enters through explicit import or migration.
RF-01 schedules the removal of the legacy Node bus and the move to a typed Core read model in later slices.
[RF-01 plan](https://github.com/ahuelsmann/AGENTSflow/issues/71)
