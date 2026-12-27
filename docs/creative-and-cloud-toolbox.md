# Creative & Cloud Toolbox Registry

Canonical registry of creative, media, cloud-compute, and multi-model tools available across the `AGENTSflow` ecosystem. Every agent and specialist role uses this registry to select the right tool for the right repository without introducing cross-repo bloat or unexpected costs.

> **Zero-Surprise Cost Guardrail:** Only use tools marked **`0 €` (CC0 / MIT / Open Source)** or **included in existing subscriptions**. **NEVER** incur extra cloud spend, paid API overages, pay-per-use compute, or paid asset purchases without explicit maintainer approval from Andreas.

## Master Registry of Available Paid & Free Tools and CLIs

| Tool / CLI | Category | Primary Capabilities | License / Cost Status |
| --- | --- | --- | --- |
| **Google Antigravity** | Agent Platform & IDE | Multi-agent orchestration, native subagents, workflows, skills, and MCP integrations | Included in existing subscription |
| **Nano Banana** (`image-generator`) | 2D Concept & UI Art | Concept art, Art Bible moodboards, 3D reference views, UI icons, and track/layout graphics | Included in existing subscription |
| **Google Colab Pro + `colab` CLI** | Remote GPU / Cloud Compute | Remote GPU/CPU/TPU sessions via `colab` CLI for 3D generation, batch LOD baking, and heavy Python jobs | Included in existing Colab Pro subscription (never auto-upgrade or buy extra compute units without approval) |
| **Microsoft TRELLIS** | Image-to-3D Mesh Pipeline | Generates `.glb` 3D meshes and textures from Nano Banana / reference images on Colab GPU | **MIT (`0 €`)** |
| **PolyHaven / Quaternius** | PBR & 3D Asset Libraries | Verified `0 €` CC0 1.0 PBR texture sets (albedo, roughness, normal, metallic), HDRIs, and modular `.glb` kits | **CC0 1.0 (`0 €`)** |
| **Gemini TTS / Lyria Audio / Veo Video** (`gemini-api` CLI) | Audio, Music & Video | Speech/narration (TTS), procedural music & ambience (Lyria), cinematics & teasers (Veo), and Gemini Deep Research | Included in existing Gemini subscription / quota (never exceed free/included tier without approval) |
| **Google Drive Plugin** (`gdrive` CLI) | Cloud Storage & Exchange | Cross-device asset staging, large binary sharing, and document export/backup outside Git | Included in existing Google account |
| **Claude Opus 5.6** | Frontier LLM (`Architect`) | Architecture, security, concurrency, mechanics/economy balance, and independent cross-family review | Included in existing Anthropic subscription |
| **Codex GPT-6.2 / 6.3** (`GPT-6.2 Sol` / `GPT-6.3`) | Frontier LLM (`Systems`) | Build graphs, Godot Forward+ shaders, deterministic simulation formulas, protocols, and systems verification | Included in existing OpenAI subscription |
| **Miko** (`AGENTSflow #89`) | External Independent Advisor | Asynchronous, read-only architectural impulses, product feedback, and cross-project reviews (zero write/release authority) | Included in existing ChatGPT subscription |

## Per-Repo Tool Distribution

Tool usage is **strictly scoped per repository** so non-game repositories stay lean and game repositories have a complete visual/audio pipeline:

| Repository | Approved Active Toolbox | Explicitly Out of Scope |
| --- | --- | --- |
| **`Civitas`** | **Nano Banana** -> **`colab` CLI** (**Microsoft TRELLIS** MIT `.glb` + 3-tier LOD bake), **PolyHaven / Quaternius** CC0 1.0 assets, **Gemini TTS / Lyria Audio / Veo Video**, **Godot Forward+ Visual-Gate** (`game-art-director`, `game-mechanics-designer`, `graphics-performance-engineer`) | Paid stock stores, non-CC0/non-MIT assets without license review |
| **`MOBAflow`** | **`head-of-ui-ux`** (Fluent Design 2, Light/Dark, accessibility), **Gemini Deep Research**, **Nano Banana** (UI/track graphics & schematic visuals), optional **Gemini TTS** | 3D mesh pipelines (TRELLIS, PolyHaven/Quaternius 3D kits), Godot rendering tools, video pipelines |
| **`MONEYflow`** | **`security-auditor`**, **`head-of-ui-ux`**, structured **data / API research** (`Gemini Deep Research`, multi-family verification) | **No 3D or media bloat** (no Nano Banana, no Colab/TRELLIS, no Lyria/Veo/TTS) |
| **`Nucleora`** | **`technical-writer`**, **`legal-and-licensing`**, **`security-auditor`**, **NuGet & Clean Architecture gates** | **No 3D, media, or game-art tooling** |

## "When -> Then" Recommendation Triggers

Agents should proactively recommend (or invoke within repo scope) the matching tool whenever one of these triggers occurs:

| When... | Then recommend / use... |
| --- | --- |
| `Civitas` needs a bespoke 3D prop, building, or unit not covered by CC0 kits | **Nano Banana** (clean reference sheet) -> **`colab` CLI** running **Microsoft TRELLIS (MIT)** to generate `.glb` -> batch 3-tier LOD bake (`near`/`medium`/`far`) -> **`game-art-director`** + **`graphics-performance-engineer`** Visual & LOD Gate. |
| `Civitas` needs grounded terrain, PBR materials, HDRIs, or modular environment props | **PolyHaven** (PBR textures/HDRIs) or **Quaternius** (modular `.glb` kits), both **CC0 1.0 (`0 €`)**, verified for provenance by **`game-art-director`**. |
| `Civitas` needs voiceover, ambient soundscapes, adaptive music, or showcase clips | **Gemini TTS** (narration/UI voice), **Lyria Audio** (music/ambience), or **Veo Video** (trailers/teasers) via `gemini-api` CLI within existing quota. |
| `Civitas` shows washed-out frames, placeholder primitives, draw-call spikes, or iGPU frame drops | Trigger **Godot Forward+ Visual-Gate** (**`game-art-director`**) and shader/`MultiMeshInstance3D`/LOD profiling (**`graphics-performance-engineer`**) with real rendered screenshots and frame-time evidence. |
| `Civitas` needs 4X / city-builder pacing, economy curve, or tech-tree verification | Invoke **`game-mechanics-designer`** backed by deterministic formulas and simulation tests verified with **Codex GPT-6.2 / 6.3** or **Claude Opus 5.6**. |
| `MOBAflow` needs Fluent 2 UI polish, track diagrams, icons, or layout graphics | Invoke **`head-of-ui-ux`** + **Nano Banana** for clean UI/track graphics; use **Gemini Deep Research** for hardware/protocol research and optional **Gemini TTS** for spoken operator cues. |
| `MONEYflow` touches financial APIs, portfolio logic, credentials, or UI clarity | Invoke **`security-auditor`** + **`head-of-ui-ux`** and structured data/API research — keep zero 3D/media dependencies. |
| `Nucleora` prepares a package release, public API change, or OSS/license check | Invoke **`technical-writer`**, **`legal-and-licensing`**, and **`security-auditor`** alongside NuGet packaging and Clean Architecture gates. |
| A heavy binary asset pack, rendered preview bundle, or cross-device export shouldn't live in Git | Stage and share via **Google Drive plugin (`gdrive` CLI)** and keep only curated, license-verified runtime assets in the repo. |
| A cross-project architectural question benefits from an independent outside perspective | Post a sanitized summary on **`AGENTSflow #89`** for **Miko** (advisory only; never secrets or authorization). |

## Related Governance

- [AGENTSflow Manifesto](../manifest.md)
- [Smart 4+4 Multi-Model Role Matrix](../agents/roles/README.md)
- Game-Design Specialist Roles: [Game Art Director](../agents/antigravity/agents/game-art-director.md), [Game Mechanics Designer](../agents/antigravity/agents/game-mechanics-designer.md), [Graphics Performance Engineer](../agents/antigravity/agents/graphics-performance-engineer.md)
