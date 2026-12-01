---
description: 'Deterministic .NET, frontend and PowerShell validation.'
applyTo: 'dashboard/tests/**,tests/**,dashboard/src/AGENTSflow.Dashboard.Web/src/test/**,src/AGENTSflow.Dashboard.Web/src/test/**,scripts/*.ps1'
---

# Testing

- Fix time through an injected `TimeProvider` and advance it explicitly. Use unique temporary directories
  and isolated SQLite databases per fixture. Dispose handles before removing fixtures.
- Assert observable behavior and verify that the intended path ran. For list checks, assert the expected
  records or count before using collection predicates. Confirm that filtered runs execute tests.
- Stub GitHub, process, HTTP and SignalR boundaries. Unit tests make zero live GitHub or network calls.
  Use in-process hosts for integration coverage where available.
- Cover regressions and relevant failure or race paths. [Repository validation commands](../../AGENTS.md#build-and-validation)
