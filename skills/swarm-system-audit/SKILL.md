---
name: swarm-system-audit
description: Cold-eye, zero-diff holistic System Audit across live runtime, cross-slice invariants, product UI/UX, and governance/Kanban drift.
---

# Swarm System Audit (`Plan -> Implement -> Review -> Audit`)

Run a **cold-eye, zero-diff System Audit** on the integrated `main` state to catch live-runtime bugs, cross-slice invariant drift, cumulative UX erosion, and governance/Kanban mismatches that diff-scoped slice reviews miss.

## 1. Mandatory Audit Triggers

Dispatch the `system-auditor` specialist role across all three model families (`Gemini 4 Carbon` primary lead, `GPT-6.2 Sol` & `Claude Opus 5.6` challengers) whenever any of these 3 triggers fires:

1. **Multi-slice issue closure & release cuts:** Before closing a multi-slice issue or cutting a semantic release version.
2. **Global contract / config / workspace / enum additions:** Whenever a shared contract, schema, configuration key, workspace entry, or enum/union variant is added — run a repo-wide assumption scan across all producers, consumers, UI views, docs, and tests.
3. **Periodic cadence (`<= 8` merged commits/slices on `main`):** Whenever `>= 8` commits/slices have landed on `main` since the last recorded `last_audit_sha` / `last_audit_at_utc`.

## 2. Cold-Eye / Zero-Diff Rules

- Audit the **shipped whole system** (`HEAD` on `main` or live deployment), not just the latest PR or worktree diff.
- Keep the audit **read-only**. Do not patch code inside the audit pass; file findings into follow-up fix slices (`implement` -> `review`) or record `PASS`.
- Record only observed runtime, grep, browser, and build/test evidence bound to the exact audited commit SHA.

## 3. The 4 Cold-Eye Audit Axes

*(Per "Affinity, Not Lock-In", any Frontier model family may rotate onto an axis based on quota headroom, preserving independent review over any family that authored part of the audited changes.)*

1. **Live Runtime & Real-Data Probe (`Systems` affinity — OpenAI GPT-6.2 Sol):**
   - Probe live health/API endpoints, startup latency, SQLite/bus/filesystem state, and logs using realistic non-trivial workspace data (not only mocked test fixtures).
   - Verify fail-closed degradation, caching coherence, and error handling under real local state.
2. **Cross-Slice & Numeric/Contract Invariants (`Architect` affinity — Anthropic Claude Opus 5.6):**
   - Run repo-wide searches (`grep`) across backend, frontend, schemas, docs, and tests for version parity, counter/WIP-limit consistency, enum/lifecycle-phase switches, scope filtering, and security/boundary guards.
   - Verify backward-compatible migrations and line-count/analyzer architecture gates hold across the entire solution.
3. **Holistic Product & UI/UX Walkthrough (`Creative` affinity — Google Gemini 4 Carbon + Browser):**
   - Walk through the rendered application end-to-end across all tabs, Light and Dark themes, desktop and narrow viewports.
   - Verify semantic color consistency (two-axis rules, WCAG AA contrast), empty/loading/error states, zero unintended horizontal scrollbars, and keyboard-only focus/ARIA navigation.
4. **Governance, Spec-Kit & Kanban Drift:**
   - Compare `manifest.md`, `agents/roles/README.md`, role cards, rules, `CHANGELOG.md`, Spec-Kit specs/plans, and Kanban board columns against actual shipped behavior and open issues.
   - Confirm local config backups and workspace locks/worktrees are clean.

## 4. SwarmBus Recording & Exit Criteria

- At audit start, publish `bus_project_sync(action: "update", workspace_id, agent, lifecycle_phase: "auditing", sol_status: "pending", opus_status: "pending", gemini_status: "pending", current_slice: "System Audit @ <short-sha>")` so stale review statuses never carry over.
- Record per-axis findings or `PASS` from `Sol`, `Opus`, and `Gemini` via `bus_project_sync` (`sol_status`, `opus_status`, `gemini_status`) and `bus_send`.
- When all 4 axes report `PASS`, stamp the verified commit with three fresh Frontier PASS verdicts in that update: `bus_project_sync(action: "update", workspace_id, agent, lifecycle_phase: "done", sol_status: "pass", opus_status: "pass", gemini_status: "pass", sol_model: "gpt-6.2-sol", opus_model: "claude-opus-5-6", gemini_model: "gemini-4-carbon-medium", last_audit_sha: "<head-sha>", last_audit_at_utc: "<iso-utc>", decision: "System Audit PASS @ <short-sha>")` so the Dashboard resets `CommitsSinceLastAudit` to `0`.
- If any Blocker/High/Medium finding is discovered, record `findings`, keep `last_audit_sha` at the prior verified commit, and hand off fix slices before cutting the release or closing the issue.
