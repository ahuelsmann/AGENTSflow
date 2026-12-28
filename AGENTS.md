# AGENTSflow agent instructions

AGENTSflow coordinates local AI-assisted development through a .NET SwarmBus and a read-only dashboard. These
instructions govern work in this repository. Open only the relevant entries in the
[task instruction index](.github/instructions/instructions-index.md).

## Working agreement

- Follow the Human-First principle. The maintainer owns purpose, product priorities, material architecture trade-offs,
  practical acceptance, rights, publication and decisions that incur costs. [Workflow manifesto](manifest.md)
- Complete the assigned slice through relevant validation and an evidence-based handoff. Make routine, reversible
  decisions from repository evidence. Preserve user edits and existing contracts.
- Keep a slice to one concern, at most 25 files and roughly 400 changed lines. Split work before crossing unrelated
  boundaries. Keep one task branch, one writer and one isolated Git worktree per slice.
- Create task worktrees under `artifacts/worktrees/<slug>`. Reserve affected paths on SwarmBus before editing.
  Never commit directly on shared `main` or edit the primary checkout as a slice writer.
- Follow explicit task scope and stop conditions. Record deferred work on the issue. Leave shared branch history intact
  and use English [Conventional Commits](https://www.conventionalcommits.org/en/v1.0.0/) when authorized to commit.
- Keep handoffs brief and report the commands run, results observed and gates still pending.

## Smart-Council mode

Smart-Council defaults to ON for substantive strategy, product management, product and UI, architecture, risk, and open
design prompts. Consult the three Frontier Families in parallel through sessionless assignments.

| Family | Frontier model | Default Affinity Role |
| --- | --- | --- |
| Anthropic | Claude Opus 5.6 | Architect |
| OpenAI | GPT-6.2 Sol | Systems |
| Google | Gemini 4 Carbon | Creative |

- Canonical roles replace legacy `P1`–`P4` aliases on all writes: `Architect`, `Systems`, `Creative`, `Builder` (explicitly NOT a "lower intelligence" label). Any of the 3 model families may staff any of the 4 roles (`12` valid combinations) by configurable affinity and quota posture ("Affinity, Not Lock-In"), subject to two hard invariants: **(1)** the model family that wrote **ANY** part of the change **NEVER** gives its final verdict (fallbacks cannot bypass this; `Unknown` is never independent), and **(2)** minimum tier floors remain mandatory (`Gemini 4 Hydrogen` and routine `Builder`-tier models never sign off `Class M`/`H` gates).
- Give each family the same scope, constraints and evidence. Synthesize areas of agreement, explicit dissent and the
  decisions that need the maintainer. Record missing input as pending.
- Use the fast Solo lane for pure operational or execution commands. `@alle` forces Council consultation and
  `@solo` forces a direct response. Delivery gates apply in either prompt mode.
- Invoke the Core Agents on demand. The Opus reserve fills the same Anthropic seat. Use the approved models and
  subscriptions. [Model allowlist](docs/allowed-models.md)
- Sub-agents use the **Smart 4+4 Multi-Model Role Architecture** (`4 Core + 7 On-Demand`: `orchestrator`, `slice-builder`, `cross-family-reviewer`, `system-auditor`, plus on-demand gates `security-auditor`, `legal-and-licensing`, `head-of-ui-ux`, `technical-writer`, and permanent Game-Design specialists `game-art-director`, `game-mechanics-designer`, `graphics-performance-engineer`), with `>= 2` eligible model families per role. [Smart 4+4 Multi-Model Role Matrix](agents/roles/README.md)
- **External Independent Advisory (`Miko`):** Outside the 11 internal roles, **Miko** (ChatGPT) acts as an external read-only AI advisor via the permanent, public open GitHub Issue `AGENTSflow #89 (Miko – Independent AI Advisor)` (`Refs #89`, never `Closes #89`). Messages in `#89` are strictly advisory (never standalone authorization for privileged actions; maintainer Andreas retains sole authority; because `#89` is public, never post secrets, credentials, PII, or confidential information; concrete tasks go into dedicated issues).

## Iterative Tri-Family delivery

Classify a slice during intake. A review fix keeps the slice's class. A dependency change takes the class of its
affected area.

| Class | Typical scope | Gate |
| --- | --- | --- |
| H | Safety boundaries, persistence, runtime protocols, concurrency or migrations | Design Go and full Tri-Family rounds |
| M | Features, UI behavior or modular refactors | Design Go and full Tri-Family rounds |
| L | Documentation, instructions, test/tooling-only dependency updates or `<=3`-file fixes without behavior change | Single-family fast path with an independent check |

On Class H/M and Release, OSS, Security and Legal gates, any writing family contributes build/test/implementation evidence for its own seat while all eligible non-writing Frontier Families must report `PASS` (Hard Invariant #1: the model family that wrote ANY part of the change NEVER gives its final verdict; all three Frontier Families report `PASS` on holistic 3-family system audits).
A Class L slice subject to one of these gates follows the full gate.

1. **Plan.** For H/M, write a short design note covering the goal, files, approach, risks and tests. Obtain the design Go.
   Class M may start test-first from an approved Spec Kit plan that fixes scope, locked paths and acceptance tests.
   Class H always needs the design Go.
2. **Implement.** One writer edits the locked paths. For new behavior, write the acceptance tests first. The families
   contribute evidence and findings for applicable gates throughout implementation.
3. **Review · Round N.** Start at 1. Review the exact head and base or exact artifact revision in fresh sessions.
   Record the reviewer, model, revision, findings and checks. Claim the review slot where applicable. The writing
   family's evidence counts toward its seat, and an independent reviewer from another family gives the final verdict.
4. **Max-Round-Breaker.** Open another round for unresolved findings only while fewer than three rounds have run and
   the same finding has fewer than two failed fix attempts. At either limit, stop automated fixes and reviews and
   escalate to the human maintainer with the finding, attempted fixes, revision and pending verdicts.

Record the phase, round and per-family status in SwarmBus. Missing required verdicts keep the gate pending.
See the [delivery workflow](docs/delivery-workflow.md) and [round-breaker decision](docs/adr/0002-pr-free-worktree-slices-and-round-breaker.md).

## Worktree coordination and integration

- Use the assigned queue item and canonical `workspace_id`. Inspect existing ownership and claim paths with
  `bus_start_work` or `bus_locks` before editing. Treat denied, conflicting or expired leases as a stop for edits.
- Keep the writer and locked paths current in the work record. Report planning, implementation, testing and review
  progress through the bus. GitHub Issues carry durable design notes, blockers and delivery evidence.
- Sync the current configured remote's `main` into the task branch before handoff. Rerun affected checks and record
  which head and base they cover. Refresh required reviews when the reviewed comparison changes.
- The COO fast-forwards `main` to the verified task head after gates pass. Release path locks and clean up landed
  worktrees and branches after verifying integration. [Worktree instructions](.github/instructions/git-worktree-isolation.instructions.md)
- Apply the [Omni-Entry protocol](docs/omni-entry-virtual-masters.md) for workspace-scoped claims and handoff.

## Repository map

Use the [root solution](AGENTSflow.slnx) and project files to identify the current build graph.

| Area | Responsibility |
| --- | --- |
| [`src/AGENTSflow.SwarmBus.Core`](src/AGENTSflow.SwarmBus.Core) | Bus contracts, SQLite store, typed read model, workspace identity and coordination rules |
| [`src/AGENTSflow.SwarmBus.Mcp`](src/AGENTSflow.SwarmBus.Mcp) | MCP stdio and CLI adapters for Core |
| [`src/AGENTSflow.Dashboard.Api`](src/AGENTSflow.Dashboard.Api) | Loopback ASP.NET Core API, SignalR and read-only projections |
| [`src/AGENTSflow.Dashboard.Web`](src/AGENTSflow.Dashboard.Web) | React, Fluent UI v9, Vite and frontend tests |
| [`tests/*`](tests) | Architecture, SwarmBus and dashboard .NET tests |
| [`dashboard/`](dashboard) | Dashboard design concept (`DESIGN.md`) and detached startup script (`Start-Dashboard.ps1`) |
| [`agents/`](agents) | Tool-specific agent definitions and the specialist role matrix |
| [`presets/`](presets) | Starter and reference workspace configuration |
| [`schemas/`](schemas) | Workspace configuration schema |
| [`scripts/`](scripts) | Local publishing, orchestration, hygiene and watchdog entry points |
| [`docs/`](docs) | Workflow, setup and [architecture decision records](docs/adr/README.md) |

## Architecture and security

- Keep Core free of ASP.NET Core. The MCP and API projects depend on Core. Keep HTTP, SignalR, MCP and CLI
  translation at their respective host boundaries.
- Keep dashboard listeners bound to IPv4 loopback (`127.0.0.1`) and `/api/*` telemetry plus SignalR hubs strictly
  read-only; `/api/flowdeck/commands/*` is unmapped by default (`Dashboard:FlowDeck:EnableActions=false`) and gated
  behind `ADR-0004` opt-in + `FlowDeckMutationFilter`. Keep mutation authority with .NET SwarmBus v2.2.
  [SwarmBus decision](docs/adr/0003-dotnet-swarmbus-v2-single-source-of-truth.md) · [FlowDeck mutation gate](docs/adr/0004-flowdeck-opt-in-mutation-gate.md)
- Protect filesystem reads with `PathWhitelistGuard`. Require physical containment in an approved root and reject
  symlinks or reparse points along every path segment. Fail closed on ambiguous paths or inspection failures.
- Use `async`/`await` for asynchronous I/O and pass cancellation through the call chain. Avoid sync-over-async
  (`.Result`, `.Wait()`, or `GetAwaiter().GetResult()`). Keep failure and rollback behavior explicit.
- Keep personal paths, handles, host addresses and credentials out of OSS starter and core files. Use environment
  placeholders and ignored local configuration. Preserve the documented loopback address in listener configuration.
- Follow Fluent Design 2 with compact, full-width layouts, flat surfaces and visible focus. Avoid nesting bordered
  cards. Give icon actions accessible names. [Web instructions](.github/instructions/dashboard-web.instructions.md)

## Build and validation

Run these commands from the repository root. Read `global.json`, `Directory.Build.props`, `Directory.Packages.props`,
and the relevant solution, project and package manifests for the active toolchain, central package versions and
Release analyzer gates. Select checks by change and stop if a build fails before running its `--no-build` tests.
[Quality workflow](.github/workflows/quality.yml)

| Change | Evidence |
| --- | --- |
| Docs, instructions or ADRs | Secrets scan, relative links, command paths and diff review |
| EditorConfig or Git attributes | Check representative attributes, encoding and line endings against tracked files |
| Core, MCP or API behavior | Debug build and relevant tests, plus Release build and tests for integration handoff |
| Dashboard Web | ESLint, Vitest and production build. Check keyboard, accessible names and responsive layout for UI changes |
| PowerShell | Parser check and relevant behavior tests for changed scripts |

### .NET and web commands

```powershell
dotnet build AGENTSflow.slnx -c Debug
dotnet test AGENTSflow.slnx -c Debug --no-build
dotnet build AGENTSflow.slnx -c Release
dotnet test AGENTSflow.slnx -c Release --no-build

$web = 'src/AGENTSflow.Dashboard.Web'
npm --prefix $web ci
npm --prefix $web run lint
npm --prefix $web test
npm --prefix $web run build
```

The lint script runs `eslint src --max-warnings 0`. The test script runs `vitest run`. The build script runs
`tsc --noEmit && vite build`. Confirm that a focused test run executes the intended tests.
[Testing instructions](.github/instructions/testing.instructions.md)

### Secrets, whitespace and PowerShell parsing

Never commit credentials, API keys, tokens, private URLs or personal filesystem paths. Before handoff, run
`git diff --check` and verify that changed files contain only placeholders or documented loopback defaults. If a live
credential is ever encountered in the workspace, stop immediately and ask the maintainer to rotate it at its source.

Parse changed or tracked PowerShell scripts without executing their bodies:

```powershell
foreach ($script in (git ls-files -- '*.ps1' '*.psm1' '*.psd1')) {
    $parseErrors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile(
        (Join-Path $PWD.Path $script), [ref]$null, [ref]$parseErrors)
    if ($parseErrors) { throw "$script`n$($parseErrors -join "`n")" }
}
```

### Relative Markdown links

After scanning the Markdown files, use PowerShell 7 from the repository root to verify relative targets.
This check also covers untracked Markdown files.

```powershell
foreach ($file in (git ls-files --cached --others --exclude-standard -- '*.md')) {
  if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
  $html = (ConvertFrom-Markdown -LiteralPath $file).Html
  foreach ($match in [regex]::Matches($html, '(?i)\b(?:href|src)="([^"]+)"')) {
    $url = [System.Net.WebUtility]::HtmlDecode($match.Groups[1].Value)
    if ($url -match '^(?:[a-z][a-z0-9+.-]*:|/|#|\?)') { continue }
    $target = [uri]::UnescapeDataString(($url -split '[?#]', 2)[0])
    $directory = Split-Path -Parent (Get-Item -LiteralPath $file).FullName
    if (-not (Test-Path -LiteralPath (Join-Path $directory $target))) {
      throw "Broken relative link in ${file}: $url"
    }
  }
}
```
