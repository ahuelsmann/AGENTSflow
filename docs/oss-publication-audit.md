# Open-Source Pre-Publication Security & History Audit

> **Status:** Active Gate (`#57 Slice 4`) · **License:** [MIT](../LICENSE) · **Publication Authority:** Human Maintainer Only (`Level Human`)

This document records the pre-publication security, configuration, and Git-history audit for **AGENTSflow** and defines the mandatory human verification checklist before publishing the repository publicly.

---

## 1. Executive Verdict & Scope

| Audit Dimension | Result | Evidence |
| --- | --- | --- |
| **Open-source license** | **PASS** | Permissive [MIT License](../LICENSE) at repository root and `MIT` SPDX expression in `Directory.Build.props` |
| **Cross-platform CI gate** | **PASS** | [`.github/workflows/quality.yml`](../.github/workflows/quality.yml) runs whitespace/EOL checks, PowerShell AST parsing, Markdown relative-link validation, JSON UTF-8/BOM validation, NuGet + npm vulnerability audits, and Release build/test gates across `ubuntu-latest` and `windows-latest` (`persist-credentials: false`, `contents: read`) |
| **Runtime loopback & path containment** | **PASS** | Shipped [`appsettings.json`](../src/AGENTSflow.Dashboard.Api/appsettings.json), [`presets/starter.swarm.json`](../presets/starter.swarm.json), and [`presets/mobaflow.swarm.json`](../presets/mobaflow.swarm.json) default strictly to `http://127.0.0.1:5179`; [`schemas/swarm.config.schema.json`](../schemas/swarm.config.schema.json) enforces loopback-only bind hosts (`127.0.0.1`, `localhost`, `[::1]`); [`PathWhitelistGuard.cs`](../src/AGENTSflow.Dashboard.Api/Security/PathWhitelistGuard.cs) blocks credential, `.env`, private-key, and non-loopback paths |
| **Credentials / tokens / private keys in current tree** | **PASS (`0` findings)** | `0` API keys (`sk-`, `sk-proj-`, `sk-svcacct-`, `sk-admin-`, `sk-ant-`, `AIza`), GitHub tokens (`ghp_`, `gho_`, `ghu_`, `ghs_`, `ghr_`, `github_pat_`), Slack tokens, AWS keys, or PEM/OpenSSH private keys across 100% of tracked files (`git ls-files`, zero exclusions) |
| **Credentials / tokens / private keys in full Git history** | **PASS (`0` findings)** | `0` findings across all `145` reachable commits on `main` (`9f7a550` .. `ce34590`, `0` tags) and across all local/remote refs (`git log --all -p`) |
| **Git-history & GitHub platform metadata review** | **ACTION REQUIRED BY HUMAN** | Historical commit headers contain `1` personal maintainer email address, early pre-`#57` commits contain local `<drive>:\Repo\...` checkout paths and sibling project names, and flipping an existing private GitHub repo to `PUBLIC` also exposes historical Issues (`#1`–`#71`), PRs, comments, and Actions logs |

**Overall Technical Readiness:** The current tracked tree is **publication-ready** under MIT once all `#57` slices merge to `main`. Because Git history headers and GitHub platform artifacts (Issues `#1`–`#71`, PR comments, workflow logs) carry maintainer/project history, **how** the repository is published (`Option A` vs. `B` vs. `C` / `D` in Section 4) is an explicit human maintainer decision.

---

## 2. Automated Architecture Fitness Gates

Continuous OSS readiness is enforced on every build and pull request by three xUnit test suites:

1. **[`OpenSourceReadinessArchitectureTests.cs`](../tests/AGENTSflow.Architecture.Tests/OpenSourceReadinessArchitectureTests.cs)** (`AGENTSflow.Architecture.Tests`):
   - **Tracked-file enumeration via `git ls-files -z`** with a deterministic filesystem fallback skipping `.git/`, `bin/`, `obj/`, `node_modules/`, `dist/`, and `artifacts/` so local or CI build outputs never cause false positives or mask tracked files across Linux and Windows.
   - **Zero credential/secret literals** across all tracked files with zero exclusions (`(?<![A-Za-z0-9_])gh[pousr]_[A-Za-z0-9]{20,}`, `github_pat_[A-Za-z0-9_]{20,}`, `sk-ant-[A-Za-z0-9_\-]{20,}`, `(?<![A-Za-z0-9_\-])sk-(?:proj-[A-Za-z0-9_\-]{20,}|svcacct-[A-Za-z0-9_\-]{20,}|admin-[A-Za-z0-9_\-]{20,}|[A-Za-z0-9]{24,})`, `AIza[0-9A-Za-z\-_]{35}`, `AKIA[0-9A-Z]{16}`, `-----BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY-----`, `xox[baprs]-[0-9A-Za-z-]{10,}`).
   - **Zero personal home-directory paths** (`C:\Users\<user>`, `C:/Users/<user>`, `/Users/<user>/`, `/home/<user>/`) across all non-test tracked files, with matched OS usernames automatically redacted (`<redacted>`) in failure output so CI logs never echo PII.
   - **Neutral OSS entrypoints:** [`presets/starter.swarm.json`](../presets/starter.swarm.json), [`CONTRIBUTING.md`](../CONTRIBUTING.md), [`SECURITY.md`](../SECURITY.md), [`CODE_OF_CONDUCT.md`](../CODE_OF_CONDUCT.md), [`.github/ISSUE_TEMPLATE/bug_report.yml`](../.github/ISSUE_TEMPLATE/bug_report.yml), [`.github/ISSUE_TEMPLATE/feature_request.yml`](../.github/ISSUE_TEMPLATE/feature_request.yml), and [`.github/workflows/quality.yml`](../.github/workflows/quality.yml) contain zero occurrences of maintainer-specific or sibling-project literals (`ahuelsmann`, `MOBAflow`, `MONEYflow`, `SentiX`, `C:\Repo`, `C:/Repo`).
   - **Loopback-only default bind URLs:** [`appsettings.json`](../src/AGENTSflow.Dashboard.Api/appsettings.json) and `presets/*.swarm.json` default strictly to `127.0.0.1` (never `0.0.0.0`, `[::]`, `*`, or `+`), and [`schemas/swarm.config.schema.json`](../schemas/swarm.config.schema.json) restricts `bindUrl` to loopback hosts (`127.0.0.1`, `localhost`, `[::1]`) while rejecting non-loopback and wildcard bind hosts.
   - **Root [`.gitignore`](../.gitignore) safety invariants:** Enforces ignore rules and `git check-ignore` coverage for `swarm.config.json`, `*.db` (`*.db-shm`, `*.db-wal`), `artifacts/`, and `appsettings.Development.json`.
   - **Post-merge decoupling guard (`#57 Slice 3` + `Slice 4`):** Automatically activates whenever `examples/mobaflow/` is present, asserting that every tracked file under `agents/`, `skills/`, and `scripts/` contains zero occurrences of `ahuelsmann`, `C:\Repo`, or `C:/Repo`.
2. **[`SwarmWorkspaceConfigTests.cs`](../tests/AGENTSflow.Dashboard.Api.Tests/SwarmWorkspaceConfigTests.cs) & [`PathWhitelistGuardTests.cs`](../tests/AGENTSflow.Dashboard.Api.Tests/PathWhitelistGuardTests.cs)** (`AGENTSflow.Dashboard.Api.Tests`):
   - Validates `starter.swarm.json` and `mobaflow.swarm.json` loading, `${ENV_VAR}` placeholder expansion, path-traversal rejection, credential-file blocking, and `LoopbackBindingGuard` enforcement.
3. **[`LayeringAndSafetyArchitectureTests.cs`](../tests/AGENTSflow.Architecture.Tests/LayeringAndSafetyArchitectureTests.cs)** (`AGENTSflow.Architecture.Tests`):
   - Enforces strict assembly and `.csproj` dependency boundaries across `AGENTSflow.SwarmBus.Core`, `AGENTSflow.SwarmBus.Mcp`, and `AGENTSflow.Dashboard.Api`, plus canonical six-project `AGENTSflow.slnx` structure.

---

## 3. Historical Git & GitHub Platform Exposure Findings

Verification commands were executed against the repository history (`main` baseline `ce34590`: `145` reachable commits from `2026-11-05` to `2026-12-02`, `0` Git tags, `257` baseline tracked files prior to Slice 4).

### 3.1 Secrets, Tokens & Private Keys in Git History — `0` Findings

- Full patch inspection across every reachable commit (`git log --all -p`) matched **`0` credentials, API keys, PATs, OAuth tokens, Slack tokens, AWS access keys, or PEM/OpenSSH private key headers**.
- No `.env`, `.pfx`, `.pem`, `.key`, `appsettings.Development.json`, `swarm.config.json`, or SQLite `*.db` state files were committed at any point in repository history.

### 3.2 Historical Commit Metadata & Pre-`#57` Path References

- **Commit author/committer headers:** `1` personal maintainer email address appears in commit author headers across the `145` historical `main` commits (alongside `1` secondary GitHub-associated committer address and `1` GitHub `dependabot[bot]` `users.noreply.github.com` address on automated dependency branches). No personal email literal is stored in current tracked documentation or source files.
- **Historical local paths and project evolution:** Prior to `#57` workspace parameterization, `10` commits on `main` modified files containing `<drive>:\Repo\...` checkout paths (`2` commits with `<drive>:/Repo/...`), `2` commits touched synthetic `<drive>:\Users\...` guard test fixtures, `74` commits referenced `MOBAflow`, and `17` commits referenced the legacy `SentiX` codename.

### 3.3 Critical GitHub Platform Exposure Warning

> [!WARNING]
> **Switching an existing GitHub repository directly from `PRIVATE` to `PUBLIC` publishes the entire GitHub repository object — not just the current `main` file tree.**
>
> A direct visibility flip immediately makes all of the following world-readable and indexable by search engines and public archive crawlers:
> 1. **All historical GitHub Issues (`#1`–`#71`) and Pull Requests**, including design notes, operational transcripts, cross-repo references, and every issue/PR comment thread.
> 2. **GitHub Actions workflow run history and logs** still within retention windows.
> 3. **Unmerged branches, Dependabot PR refs, and reachable commit diffs/headers** across the repository's object database.

---

## 4. Maintainer Publication Options & Smart-Council Recommendation

| Option | Mechanism | Pros | Cons / Residual Exposure |
| --- | --- | --- | --- |
| **Option A** | **Direct Visibility Switch (`PRIVATE -> PUBLIC` as-is)** on the existing repository | Preserves all `145+` commit SHAs, issue numbers, and existing repository settings with zero migration steps | Exposes personal maintainer email in `git log`, historical pre-`#57` path diffs, **and all historical Issues (`#1`–`#71`), PRs, comments, and Actions logs** |
| **Option B** | **`git filter-repo` History Rewrite + Direct Switch** on the existing repository | Scrubs commit author/committer email headers and historical `<drive>:\Repo` strings from Git commits | Rewrites and invalidates every historical commit SHA referenced in SwarmBus records/ADRs, requires force-pushing all refs, **and still exposes all historical GitHub Issues (`#1`–`#71`), PRs, and comments** |
| **Option C (Recommended)** | **Clean Public Release Repository from Audited `main` Tree** | Publish the audited `main` tree (after all `#57` slices merge) as a clean initial `v1.0.0` (or `v4.3.0`) MIT commit to a fresh public GitHub repository; keep the existing private repository archived intact | Public commit graph starts cleanly at `v1.0.0` / `v4.3.0` while private engineering history, SwarmBus SHA references, and Issues `#1`–`#71` remain 100% preserved and private |
| **Option D (Recommended Variant)** | **Archive-Rename Private Repo + Publish Clean Repo at Canonical Slug** | Rename the private repository (for example `AGENTSflow-archive`) to retain private Issues `#1`–`#71` and commit SHAs, then create the new public `AGENTSflow` repository at the canonical owner/repo URL from the audited `main` snapshot | **Remote push hazard if local clones are not re-pointed first:** GitHub permanently drops rename redirects the moment a new repository is created at the former canonical slug, and local `origin` remotes are **not** updated automatically — any existing local clone, worktree, or automation still pointing `origin` at the canonical slug would push private refs/history into the new public repository unless re-pointed before creation |

### Smart-Council Recommendation (`Option C` / `Option D`)

**Prefer `Option C` or `Option D`** over an in-place visibility flip (`Option A` / `Option B`):

1. **Zero PII & zero platform metadata leakage:** The public repository starts from the audited, fitness-tested `main` working tree using GitHub's `ID+handle@users.noreply.github.com` commit email, with zero historical Issues (`#1`–`#71`), PR comments, or workflow logs exposed.
2. **Lossless internal audit trail:** Keeping the private repository archived preserves every historical commit SHA referenced in SwarmBus SQLite history, ADRs, and Kanban records without destructive `git filter-repo` history rewriting.
3. **Mandatory `Option D` pre-creation safeguard:** Before creating the new public repository at the canonical slug, **stop all push automations and run `git remote set-url origin` in every local clone and worktree to point to the archived private slug (`AGENTSflow-archive`)**. Because GitHub drops rename redirects as soon as the old slug is reused and never updates local `origin` URLs automatically, leaving any local clone or worktree pointed at the canonical slug risks pushing private history/branches into the public repository.
4. **If `Option A` is ever chosen instead:** The maintainer must first manually review every historical Issue (`#1`–`#71`), Pull Request, comment, unmerged branch, and Actions workflow run on GitHub, and accept public visibility of historical commit author metadata.

---

## 5. Explicit Human Publication Gate Checklist

> [!CAUTION]
> **Hard Governance Invariant:** No AI agent, automation script, watchdog, or CI workflow is ever permitted to execute `gh repo edit --visibility public` or push private repository refs to a public remote. Public publication is strictly an irreversible **Level-Human** action.

Before publishing (whether via **Option C / D** clean release export or **Option A** visibility change), the human maintainer runs the following verification steps from a clean `main` checkout:

```powershell
# 1. Confirm clean working tree on up-to-date main and verify Git author email privacy
git status --short --branch
git config user.email   # Prefer <id>+<handle>@users.noreply.github.com before creating public commits

# 2. Run Release build with full Roslyn analyzers and warnings-as-errors (must report 0 warnings, 0 errors)
dotnet build AGENTSflow.slnx -c Release --no-incremental -p:AnalysisMode=All -p:EnforceCodeStyleInBuild=true -p:TreatWarningsAsErrors=true

# 3. Run all .NET test suites including OpenSourceReadinessArchitectureTests (all tests must PASS)
dotnet test AGENTSflow.slnx -c Release --no-build --verbosity normal

# 4. Run Dashboard Web lint, unit tests, and production bundle verification
npm --prefix src/AGENTSflow.Dashboard.Web ci
npm --prefix src/AGENTSflow.Dashboard.Web audit --audit-level=high
npm --prefix src/AGENTSflow.Dashboard.Web run lint
npm --prefix src/AGENTSflow.Dashboard.Web test -- --run

# 5. Re-verify zero tracked local config/DB files and confirm Slice-3 + Slice-4 decoupling guard is active
Test-Path examples/mobaflow   # Must be True once #57 Slice 3 is merged on main
git ls-files -- 'swarm.config.json' '*.db' '*.env*' '*appsettings.Development.json'   # Must output nothing

# 6. (Option D prerequisite ONLY — execute BEFORE creating the new public repo at the canonical slug)
# Stop all push automations, rename the private repo on GitHub to AGENTSflow-archive, and re-point EVERY
# local clone and linked worktree so none still targets the canonical public slug:
git remote set-url origin https://github.com/<owner>/AGENTSflow-archive.git
git worktree list
git remote -v
```

Once all checks report green and the maintainer has chosen the publication path (`Option C` / `D` recommended):

- Enable **GitHub Private Vulnerability Reporting** (`Settings -> Code security -> Private vulnerability reporting`) on the public repository so the workflow documented in [`SECURITY.md`](../SECURITY.md) is active on day one.
- Protect `main` with required status checks (`Docs, Scripts & Config`, `.NET Build & Test`, `Dashboard Web`) from [`.github/workflows/quality.yml`](../.github/workflows/quality.yml).
