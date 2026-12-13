# Small-batch delivery with AGENTSflow

This workflow applies to every project governed by `AGENTSflow` (`MOBAflow`, `MONEYflow`, `AGENTSflow`, future workspaces) across **Claude Code**, **ChatGPT Codex** and **Antigravity**. See the [manifest](../manifest.md) for the compact rules, the [Omni-Entry protocol](omni-entry-virtual-masters.md) for the bus lifecycle, and the [MOBAflow master coordination guide](https://github.com/ahuelsmann/MOBAflow/blob/main/.github/instructions/master-coordination.instructions.md) for product-specific gates and exceptions.

## 1. System Hierarchy (Level Human -> 4 Core Agents -> Sub-Agents)

- **Level Human:** optional `AGENTSflow Monitor` sessions are the maintainer's entry layer; they are not agents.
- **4 Sessionless Core Agents:** `GPT-6.2 Sol` (`P2`, `codex exec`), `Claude Opus 5.5` (`P1`, `claude -p`), `Claude Opus 5.5 (Fallback)` (`P1`, Antigravity Reserve), `Gemini 4 Carbon` (`P3`, Antigravity). No standing GUI/CLI sessions are required. They steer slice cutting, risk classes and the design Go; the COO (`Claude Opus 5.5`) is the sole intake and merge owner and the CPM/TD role (`GPT-6.2 Sol`) can veto a slice or lock.
- **Smart `4+4` Multi-Model Role Architecture (`4 Core + 4 On-Demand`):** Daily execution uses `orchestrator`, `slice-builder`, `cross-family-reviewer`, and `system-auditor`, while on-demand gate specialists (`security-auditor`, `legal-and-licensing`, `head-of-ui-ux`, `technical-writer`) are invoked only at release, design, OSS, security, legal, or doc gates ([Smart 4+4 Role Matrix](../agents/roles/README.md)). Every role defines `>= 2` eligible model families — zero single-model lock-in.

### Risk classes

- **`H` High (Safety, Runtime & Protocol):** `Backend`, `Common`, `MOBApi`, `MOBAdisplay` (`esp32/`), project-switch/stop logic, runtime/protocol dependencies. Design note, full Tri-Family rounds, binding safety veto.
- **`M` Medium (Features, UI & Audio):** `MOBAflow`, `MOBAsmart`, `SharedUI`, `TrackPlan.*`, `Speech.*`, `Sound`, `MOBAnews`, UI/feature dependencies. Design note, full Tri-Family rounds; `Gemini` leads UI/product review.
- **`L` Low (Docs, Wiki & Small Non-Behavioral Fixes):** documentation, instructions, `docs/`, `docs/wiki/`, `specs/`, test/tooling-only dependency updates, and `<=3`-file fixes without behavior change. Outside release, OSS, security and legal gates, the single-family fast-path applies. State intent in the commit and bus handoff. Review-fix rounds keep their slice's class; dependency updates take the class of the affected area.

## 2. Iterative Tri-Family Rounds

During intake, identify the relevant specialist roles and gates. For each applicable role on Class `H`/`M` deliverables and on any release, OSS, security or legal gate, dispatch **OpenAI GPT-6.2 Sol**, **Anthropic Claude Opus 5.5** and **Google Gemini 4 Carbon** as one primary lead and two independent cross-family challengers/verifiers. Use sessionless, on-demand assignments. Record per-role evidence on SwarmBus and hold the gate if any required verification is pending. Follow the [Tri-Family Specialist Role Matrix](../agents/roles/README.md) for assignments and evidence.

1. **Plan:** for `H`/`M`, write a short design note (10–20 lines: goal, affected files, approach, risks, tests). `Sol`, `Opus` and `Gemini` all review it before the design Go. **Fast-Start (`Class M`):** a slice whose scope, locked paths and acceptance tests are fixed in an approved Spec Kit `plan.md` may start directly with TDD (`Commit 1`: failing tests, `Commit 2`: implementation). `Class H` and unspecified features always need the design Go first.
2. **Implement:** write the acceptance tests first for new behavior. Commit small and early on the task branch; the other families record findings on the bus as the slice grows.
3. **Review · Round N:** a fresh, independent session per family reviews the exact head and base or the exact release artifact revision. Any finding opens Round `N+1` up to the Max-Round-Breaker (`3` rounds without convergence or `2` failed fix attempts on the same finding, see [ADR-0002](adr/0002-pr-free-worktree-slices-and-round-breaker.md)), at which point automated looping stops and escalates to the maintainer; otherwise the loop ends only when `Sol`, `Opus` and `Gemini` all report `PASS`. Reviewers claim `(head_sha, role)` with `bus_review_claim` (`claim` | `complete` | `release` | `list`, `ttl_minutes` default `60`) so only one reviewer runs per role per commit, and record structured per-issue findings with `bus_review_finding` (`record` | `mark-fixed` | `list`) so findings appear with AI model attribution in the dashboard. The writer's family never gives the final verdict on its own work.
4. **Audit (Cold-Eye / Zero-Diff System Audit):** Complement slice-level diff reviews with the 4-axis holistic `system-auditor` audit ([`swarm-system-audit`](../skills/swarm-system-audit/SKILL.md)): (1) Live Runtime & Real-Data Probe (`P2` Sol), (2) Cross-Slice & Contract/Numeric Invariants (`P1` Opus — repo-wide grep for version/counter/scope parity), (3) Holistic Product & UI/UX Walkthrough (`P3` Gemini Carbon + Browser — tabs, Light/Dark themes, viewports, semantic colors, keyboard a11y), and (4) Governance, Spec-Kit & Kanban Drift. Trigger an `Audit` (`Plan -> Implement -> Review -> Audit`) on:
   - Multi-slice issue closure and release cuts,
   - Global contract / config / workspace / enum additions (repo-wide assumption scan), and
   - Periodic cadence (`<= 8` merged commits/slices on `main` since the last recorded `last_audit_sha`).
5. Publish phase, round, audit metadata, and per-family status with `bus_project_sync` (`lifecycle_phase`: `plan` | `implement` | `review` | `auditing` | `done`, `round_number`, `sol_status`, `opus_status`, `gemini_status`, `last_audit_sha`, `last_audit_at_utc`). Class `L` micro-changes outside release, OSS, security and legal gates skip the rounds and use one independent check.

## 3. SwarmBus v2.2 Connectivity

- Core and Sub-Agents all report through `SwarmBus`: `bus_send`, `bus_subtasks`, `bus_locks`, `bus_project_sync`, `bus_ideas`. Nothing stays in private subagent context.
- When an issue moves to `Ready`, the Core Agents decompose it with `bus_subtasks` (`add`, `update` as status moves `pending` -> `in_progress` -> `reviewing` -> `done`, `clear_done` after merge) into parallel and sequential sub-tasks and assign allowlisted models.
- **Session start / resume:** inspect `bus_inbox`, then `bus_queue(action: "next", agent)`. A still-valid `claimed` row is returned with `resumed: true` and its lease renewed; expired leases become claimable. Unclassified items count as code (`H`/`M`) for WIP accounting: when `effectiveCodeWip = meta.code_wip + activeClaimedCodeCount >= 2`, only `L` items are eligible.
- Pass `state` on `bus_send` for recurring status messages so identical `(sender, topic, pr, issue, state)` messages deduplicate. Announce Codex handoffs with `bus_send(..., wake: true)`.
- Spontaneous ideas go to `bus_ideas` (`WIP = 1` protection). Cross-project insights use `topic="cross-project-insight"` and never edit a foreign repository.
- GitHub Issues remain the durable audit mailbox for design notes, blockers and delivery records.

## 4. Model Allowlist & Flat-Rate Budget

Only the 8 models in [allowed-models.md](allowed-models.md) may be used: `GPT-6.2 Sol`, `GPT-6.2 Astra`, `Claude Opus 5.5`, `Claude Sonnet 5.5`, `Claude Haiku 4.5` (read-only `Explore`), `Gemini 4 Carbon` (`P3` active Frontier Gemini model; `Gemini 4 Neon` is a **permitted / active** `P3` Frontier Orchestrator variant/alias normalized onto `Gemini 4 Carbon` in telemetry & dashboard catalogs — **NOT forbidden**), `Gemini 4 Hydrogen` (`P4` active fast-delivery `slice-builder` model; never gives final sign-off on `Class M`/`H` gates), `GPT-OSS 120B`. **ONLY `Claude Fable 5.2` is strictly prohibited everywhere.** Spending stays inside **ChatGPT Plus**, **Claude Pro** and **Google AI Ultra** with `0 €` extra API spend. During a quota pause the other families take over intake and reviews (`Claude Opus 5.5 (Fallback)` in Antigravity, `GPT-OSS 120B` as `P2` failover) while the required Tri-Family gate remains pending until all three specified models report.

## 5. N-Project Scopes & Private Kanban

- Each project is isolated by `workspace_id` (`mobaflow`, `moneyflow`, `agentsflow`, ...). Distribute disjoint slices in parallel across all projects and quota pools.
- **3 private GitHub Kanban boards (`MOBAflow` #1, `MONEYflow` #4, `AGENTSflow` #5) — mandatory board hygiene:** Issue lifecycle: `Planned` -> `Ready` -> `In progress` -> `In review` -> `Done`. Keep `Ready` to the top 2–3 slices; moving an issue to `Ready` is the maintainer's start trigger. The Core Council / COO must enforce live board accuracy at every phase transition: (1) check `Code WIP <= 3`, active locks and specification readiness before moving to `In progress` (and set `Writer` / `Locked areas`), (2) immediately move paused or unworked issues back to `Ready` or `Planned` so `In progress` never exceeds WIP, (3) move code-complete slices awaiting maintainer/hardware sign-off to `In review` with an evidence comment, and (4) verify `Done` when closing the issue.
- Local notebook execution only; the cloud pilot (`MOBAflow #337`) is parked.
- Keep epics separate from single-slice issues; `needs-specification` issues start with analysis and a recommendation for the maintainer.
- A slice addresses one concern, has one risk class, one branch writer and one task branch in its own worktree (about 25 files / 400 changed lines at most). At most three code slices are open and two local builders run at once per repository; documentation-only slices lock their edited files and do not count toward the code limit.

## 6. Safety, Locks & Direct-to-Main Gates

1. **Locks:** reserve paths with `bus_start_work` / `bus_locks` (explicit `workspace_id`) before editing, also in PR-free repositories. Respect foreign locks.
2. **5-Point Pre-Flight Edge-Case Gate** before review: path-separator boundaries and fail-closed reparse/symlink checks; locale-independent Windows error handling; fail-closed handling of null/empty payloads; `AggregateException`-safe rollbacks; WinUI focus visuals and `AutomationPeer` landmarks.
3. **Sync:** before handing a branch on, merge the current `main` into it and rerun affected checks. Never rebase or force-push shared branches. A pure `main` sync that leaves the slice diff untouched does not need another review round; re-verify the automated checks only.
4. **Direct-to-`main` merge (PR-free):** once build/test gates and the required Tri-Family `PASS` or eligible `Class L` fast-path check are in place, the COO merges the verified slice directly into `main`. No mandatory GitHub PRs and no separate bot GitHub accounts.
5. **Cleanup:** release locks, remove the slice worktree, delete the task branch and run `git fetch --prune` (or `Invoke-RepoHygiene.ps1`, see [hygiene-and-automation.md](hygiene-and-automation.md)). Record affected documentation and wiki pages, or why none change.
6. App, device and hardware actions require explicit maintainer authorization; the dashboard stays read-only.

To restore the setup on a new machine, use the [rebuild runbook](rebuild.md), the [versioned agents guide](../agents/README.md) and the [setup inventory](setup-inventory.md).
