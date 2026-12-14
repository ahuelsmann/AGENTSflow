# ADR-0005: Shared Modular .NET Application Framework (5th Project Spike)

- **Status:** Proposed (Spike complete; awaiting Maintainer final name selection before creating the 5th repository)
- **Date:** 2026-12-14
- **Tracking:** `AGENTSflow #88`, cross-referenced with `MONEYflow #4`, `Civitas #47`, `Civitas #62`, `Civitas #64`, and `AGENTSflow #89 (Miko – Independent AI Advisor)`

## Context

Four independent .NET 10 repositories (`MOBAflow`, `MONEYflow` / local `SentiX`, `AGENTSflow` / local `MOBAdev`, and `Civitas`) share recurring infrastructure concerns (typed JSON settings, validation/normalization, Serilog host wiring, test helpers, NuGet baseline hygiene, and AI provider abstractions) while keeping all domain logic strictly isolated inside each application.

Following Miko Handover 01 (`AGENTSflow #88`), we audited all four codebases and checked candidate names across GitHub, NuGet.org, and trademark/software collisions before creating a 5th repository.

---

## 1. Candidate Name Availability & Collision Audit

All 5 candidates have **0 NuGet.org package hits** and are **free under `github.com/ahuelsmann/<Name>`**:

| Candidate | NuGet.org | `ahuelsmann/<Name>` | Global GitHub Repos | Web / Brand / Trademark Context | Verdict |
| --- | --- | --- | ---: | --- | --- |
| **`Nucleora`** | Free (`0`) | Free | `7` | Closed bioinformatics web platform (`nucleora.org`, DNA/RNA design — unrelated domain) | **#1 Recommended** (cleanest among the 5) |
| `Syntheris` | Free (`0`) | Free | `7` | `Syntheris BV` / `Syntheris Advisory SL` (software & AI automation services) | Medium collision risk |
| `Axentis` | Free (`0`) | Free | `8` | `Axentis Technology Pvt. Ltd.` (custom software/AI) + legacy enterprise GRC brand | Medium collision risk |
| `Fundaris` | Free (`0`) | Free | `9` | Ready Technologies Ltd. (*Fundaris* investment fund reporting software) + `fundaris consulting GmbH` (Berlin) | **Not recommended** (DACH + finance overlap with `MONEYflow`) |
| `Corevia` | Free (`0`) | Free | `137` | `Corevia Tech LTD` / `Corevia Software Solutions` (fintech/CRM software) | **Not recommended** (highest collision risk) |

> **Recommendation:** Pick **`Nucleora`** from the 5 evaluated candidates (or confirm a custom alternative before creating the repository).

---

## 2. First Concrete Deliverable: Shared Configuration Infrastructure (`<Name>.Configuration`)

### Reference Analysis (`MOBAflow`)
`MOBAflow` already implements mature, battle-tested typed configuration patterns across:
- `Common/Configuration/AppSettings.cs` & `AppSettings.Sections.cs` (platform-neutral root with inline defaults and C# 13 `field` defensive clamping/trimming for hand-edited JSON resilience)
- `SharedUI/Configuration/UiSettings.cs` (`UiSettings : AppSettings` + `FeatureToggleRegistry.Normalize`)
- `SharedUI/Interface/ISettingsService.cs` implemented separately in `MOBAflow/Service/SettingsService.cs` (WinUI, `SemaphoreSlim(1,1)`, `JsonOptions.Default`) and `MOBAsmart/Service/SettingsService.cs` (MAUI)
- `specs/021-settings-input-validation/spec.md` (draft validation separating UI edits from last-known-good settings)

### Proposed Modular Package (`<Name>.Configuration`, `net10.0`, zero UI/Godot/ASP.NET dependencies)
- **`ISettingsStore<TSettings>`**: `TSettings Current { get; }`, `Task<TSettings> LoadAsync(CancellationToken)`, `Task SaveAsync(TSettings, CancellationToken)`, `Task<TSettings> ResetToDefaultsAsync(CancellationToken)`, `event EventHandler<SettingsChangedEventArgs<TSettings>>? Changed`.
- **`ISettingsNormalizer<TSettings>`** & **`ISettingsValidator<TSettings>`**: Captures defensive clamping/trimming (resilient against hand-edited JSON) and structured `SettingsValidationResult` errors before persisting.
- **`JsonFileSettingsStore<TSettings>`**: Atomic write (temp file + replace), `SemaphoreSlim(1, 1)` serialization lock, canonical `System.Text.Json` options (`CamelCase`, `PropertyNameCaseInsensitive = true`, `WriteIndented = true`), pluggable `ISettingsPathResolver` (AppData / BaseDirectory / test temp dir), and `InMemorySettingsStore<TSettings>` for deterministic tests.

### Adoption Path Across All 4 Applications
1. **`MONEYflow` (`MONEYflow #4`):** First greenfield adopter — introduces typed `MONEYflowSettings` via `<Name>.Configuration` alongside Central Package Management (`Directory.Packages.props` + `Directory.Build.props`, currently missing in `SentiX`).
2. **`Civitas` (`Civitas #47` & `#62`):** Implements `UserSettingsService` in `Civitas.Application` (zero Godot dependency) on top of `ISettingsStore<UserSettings>` to persist audio, display, language, and configurable Day/Night cycle durations (`60/5/15/5s`).
3. **`MOBAflow`:** Deduplicates WinUI (`MOBAflow/Service/SettingsService.cs`) and MAUI (`MOBAsmart/Service/SettingsService.cs`) file/lock boilerplate while keeping `AppSettings` and `UiSettings` domain classes inside `MOBAflow`.
4. **`AGENTSflow`:** Reuses validation and typed JSON loading for `DashboardOptions` and `SwarmConfig` without altering read-only security boundaries.

---

## 3. Cross-Repo Evaluation Findings (Before Committing to Further Modules)

| Area | Current State Across the 4 Repos | Recommendation |
| --- | --- | --- |
| **NuGet Dependencies & CPM** | 3/4 repos use Central Package Management (`Directory.Packages.props`); `SentiX`/`MONEYflow` still declares versions inline. Observed drift: `Microsoft.NET.Test.Sdk` (`17.14.1` vs `18.12.0` vs `18.13.0`), `NUnit3TestAdapter` (`6.3.1` vs `6.4.0`), `xunit.runner.visualstudio` (`3.1.4`/`3.1.5` vs `4.0.1`), `coverlet.collector` (`6.0.4` vs `10.1.1`). | **Do NOT build a monolithic meta-package.** Adopt CPM in `MONEYflow` first, then publish optional shared MSBuild props (`<Name>.Build`) only if cross-repo drift persists. |
| **Logging (`Serilog`)** | `MOBAflow`, `AGENTSflow`, and `MONEYflow` all code against `Microsoft.Extensions.Logging.Abstractions` (`ILogger<T>`); only `MOBAflow` WinUI configures `Serilog` (`4.4.1`) as a host sink (`WinUiSerilogConfigurator.cs`). `Civitas.Core` stays zero-dependency. | Keep all libraries on `ILogger<T>`. Package reusable Serilog host bootstrap (rolling files, async sink, enrichers, secret redaction) as a separate opt-in module **`<Name>.Logging.Serilog`**. |
| **Test Infrastructure (`NUnit` vs `xUnit`)** | Exact 50/50 split: `NUnit 5.0.0` in `MOBAflow` & `Civitas` vs. `xUnit 2.9.3` in `AGENTSflow` & `MONEYflow`. Zero `FluentAssertions`/`Shouldly` anywhere (intentional license hygiene). | Keep core test helpers (`TempDirectorySandbox`, `InMemorySettingsStore`, deterministic clock helpers) **framework-agnostic** in **`<Name>.Testing`**, with an optional thin **`<Name>.Testing.NUnit`** adapter. Avoid forced big-bang migration of existing xUnit suites. |
| **Provider-Agnostic AI Abstraction** | `MONEYflow.DecisionSwarm` already has the cleanest HTTP LLM abstraction (`ILlmClient`, `TieredLlmClient`, `OpenAiCompatibleLlmClient`, `AnthropicLlmClient`); `AGENTSflow` abstracts CLI turns (`IAgentTurnAdapter`); `MOBAflow` abstracts TTS (`ISpeechProvider`). | Extract a thin **`<Name>.AI.Abstractions`** module (aligned with `Microsoft.Extensions.AI` or a minimal zero-bloat `ILlmClient` contract) targeting `MONEYflow` cloud providers and `Civitas #64` Local AI First (Ollama/ONNX), kept strictly separate from CLI agent turns (`IAgentTurnAdapter`). |
| **Packaging & Versioning** | All 4 repos target `net10.0`, `Nullable=enable`, `TreatWarningsAsErrors=true`, `NuGetAudit=all`. | **Single repository, multiple independent NuGet packages** (`<Name>.Configuration`, `<Name>.Logging.Serilog`, `<Name>.Testing`, `<Name>.AI.Abstractions`) published to GitHub Packages (or local NuGet feed) with independent SemVer tags — never a monolith. |

---

## Consequences

- **No premature monolith:** Every consumer installs only the exact package(s) it needs (`Civitas.Core` remains strictly 0-NuGet).
- **Immediate next step upon Maintainer name approval:** Create `ahuelsmann/<ChosenName>`, scaffold Slice 1 (`<ChosenName>.Configuration` + unit tests + CI), and integrate into `MONEYflow #4` and `Civitas #47`.
