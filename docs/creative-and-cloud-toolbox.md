# Creative & Cloud Toolbox Registry

Canonical registry of creative, media, cloud-compute, and multi-model tools available across the `AGENTSflow` ecosystem. Every agent and specialist role uses this registry to select the right tool for the right repository without introducing cross-repo bloat or unexpected costs.

> **Zero-Surprise Cost Guardrail:** Only use tools marked **`0 €` (CC0 / MIT / Open Source)** or **included in existing subscriptions**. **NEVER** incur extra cloud spend, paid API overages, pay-per-use compute, or paid asset purchases without explicit maintainer approval from Andreas.

## Master Registry of Available Paid & Free Tools and CLIs

| Tool / CLI | Category | Primary Capabilities | License / Cost Status |
| --- | --- | --- | --- |
| **Google Antigravity** | Agent Platform & IDE | Multi-agent orchestration, native subagents, workflows, skills, and MCP integrations | Included in existing subscription |
| **Nano Banana** (`image-generator`) | 2D Concept & Ideation *(Internal Only)* | Internal moodboards, concept sketches, and UI ideation (**never** used as acceptance proof — visual gates require real in-engine renders or live app captures) | Included in existing subscription |
| **Blender** (`blender --background --python`) | 3D Authoring, Rigging & Animation | Editable `.blend` source authoring, procedural & manual modeling, PBR shading, rigging, animation, and 3-tier LOD `.glb` export via Python CLI | **GPL (`0 €`)** |
| **Material Maker** | Procedural PBR Materials | Godot-based node-graph PBR material authoring (albedo, normal, roughness, metallic) with CLI batch export (open-source Substance Designer alternative) | **MIT (`0 €`)** |
| **`gltfpack` (`meshoptimizer`)** | 3D Mesh & glTF Optimization | Automated CLI `.glb` compression, vertex-cache optimization, and LOD simplification for build & asset-lint pipelines | **MIT (`0 €`)** |
| **MeshLab** (`pymeshlab`) | 3D Mesh Analysis & Repair | Automated topology/normal inspection, polygon decimation, and mesh cleanup via GUI or Python CLI | **GPL (`0 €`)** |
| **ArmorPaint** | 3D PBR Texture Painting | Direct PBR texture painting on 3D meshes (open-source Substance Painter alternative) | **Open Source (`0 €` self-build)** |
| **RenderDoc** | Graphics & Frame Debugging | Industry-standard Vulkan/DirectX single-frame capture and draw-call, shader, texture, and overdraw inspection | **MIT (`0 €`)** |
| **Tracy Profiler** | CPU / GPU Performance Profiling | Real-time nanosecond-resolution CPU/GPU frame-time profiling for engines and native/.NET workloads | **BSD (`0 €`)** |
| **Inkscape** (`inkscape` CLI) | 2D Vector Graphics & UI Icons | Crisp SVG authoring and headless CLI rasterization to PNG for UI icons, emblems, diagrams, and crisp HUD assets | **GPL (`0 €`)** |
| **Krita** | 2D Digital Painting & Animation | Hand-painted 2D textures, seamless tiles, and frame-by-frame 2D animation | **GPL (`0 €`)** |
| **FFmpeg** (`ffmpeg` / `ffprobe` CLI) | Video Encoding & Visual Diff | Deterministic MP4/WebM encoding, clip compression, audio/video muxing, and automated SSIM/PSNR video quality checks | **LGPL / GPL (`0 €`)** |
| **Synfig Studio / OpenToonz** | 2D Rigging & Vector Animation | 2D bone/vector rigging and cut-out / traditional animation workflows | **GPL / BSD (`0 €`)** |
| **Audacity** | Audio Editing & Mastering | Audio trimming, normalization, noise reduction, and SFX/voice post-processing | **GPL (`0 €`)** |
| **LMMS / Surge XT** | Music Production & Synthesis | Open-source DAW and wavetable synthesizer for soundtracks and ambient audio | **GPL (`0 €`)** |
| **jsfxr / Bfxr** | Procedural Sound Effects | Fast procedural UI clicks, alerts, and retro/stylized game sound effects | **Open Source (`0 €`)** |
| **Playwright** | Web / Dashboard UI Verification | Deterministic headless browser automation, E2E UI tests, live screenshots, and video captures across Light/Dark themes | **Apache 2.0 (`0 €`)** |
| **Graphviz / D2 / Mermaid CLI** | Architecture & Code Diagrams | Automated, Git-versionable architecture, sequence, and data-flow diagram generation directly from code | **Open Source (`0 €`)** |
| **Bruno** | Local API Testing | Offline, Git-friendly API collection runner and inspector (open-source Postman alternative without cloud lock-in) | **MIT (`0 €`)** |
| **Google Colab Pro + `colab` CLI** | Remote GPU / Cloud Compute | Remote GPU/CPU/TPU sessions via `colab` CLI for 3D generation, batch LOD baking, and heavy Python jobs | Included in existing Colab Pro subscription (never auto-upgrade or buy extra compute units without approval) |
| **Microsoft TRELLIS** | Image-to-3D Mesh Pipeline | Generates `.glb` 3D meshes and textures from Nano Banana / reference images on Colab GPU | **MIT (`0 €`)** |
| **PolyHaven / Quaternius** | PBR & 3D Asset Libraries | Verified `0 €` CC0 1.0 PBR texture sets (albedo, roughness, normal, metallic), HDRIs, and modular `.glb` kits | **CC0 1.0 (`0 €`)** |
| **Gemini TTS / Lyria Audio / Veo Video** (`gemini-api` CLI) | Audio, Music & Video | Speech/narration (TTS), procedural music & ambience (Lyria), cinematics & teasers (Veo), and Gemini Deep Research | Included in existing Gemini subscription / quota (never exceed free/included tier without approval) |
| **Google Drive Plugin** (`gdrive` CLI) | Cloud Storage & Exchange | Cross-device asset staging, large binary sharing, and document export/backup outside Git | Included in existing Google account |
| **Claude Opus 5.6** | Frontier LLM (`Architect`) | Architecture, security, concurrency, mechanics/economy balance, and independent cross-family review | Included in existing Anthropic subscription |
| **Codex `GPT-6.2 Sol`** (`gpt-6.2-sol`) | Frontier LLM (Default `Systems`) | Default OpenAI `Systems` seat for build graphs, deterministic simulation formulas, protocols, CI/verification, and cross-family reviews | Included in existing OpenAI subscription |
| **Codex `GPT-6.3 Astra`** (`gpt-6.3-astra`) | Frontier LLM (Graphics & 3D Consultation) | Approved OpenAI Frontier specialist consulted for complex 3D procedural geometry, shaders, rendering pipelines, and animation tasks | Included in existing OpenAI subscription |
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
| A 3D pilot or game project needs editable source meshes, procedural PBR materials, or smaller `.glb` bundles | Author editable `.blend` sources in **Blender** (`--background --python`), generate tileable PBR sets in **Material Maker**, and optimize/compress `.glb` LODs via **`gltfpack` (`meshoptimizer`)** or inspect topology with **MeshLab**. |
| A graphics workload hits draw-call spikes, shader glitches, or unexpected frame-time regressions | Capture a single Vulkan/DirectX frame in **RenderDoc** for draw-call/shader/overdraw inspection, profile CPU/GPU hotspots in **Tracy Profiler**, and consult **`GPT-6.3 Astra`** (`graphics-performance-engineer`) for shader/procedural-geometry/animation fixes while keeping **`GPT-6.2 Sol`** as default `Systems` lead. |
| A 3D or game workspace needs complex procedural geometry, custom shaders, or animation logic | Consult **`GPT-6.3 Astra`** (OpenAI Frontier graphics & 3D specialist) via **`graphics-performance-engineer`** (or alongside **`game-art-director`** / **`game-mechanics-designer`**), keeping **`GPT-6.2 Sol`** as the default OpenAI `Systems` seat for build graphs, protocols, and core verification. |
| A project needs crisp vector UI icons, 2D animations, or compact 1080p visual-evidence clips | Generate/export SVGs via **Inkscape** CLI (or paint/animate in **Krita** / **Synfig Studio** / **OpenToonz**) and encode/diff visual-gate clips (MP4/WebM, SSIM/PSNR) with **FFmpeg**. |
| A web/desktop/backend project needs deterministic UI verification, API regression checks, or code diagrams | Run E2E captures via **Playwright**, offline Git-tracked API collections via **Bruno**, and automated architecture diagrams via **Graphviz / D2 / Mermaid CLI**. |

## Related Governance

- [AGENTSflow Manifesto](../manifest.md)
- [Smart 4+4 Multi-Model Role Matrix](../agents/roles/README.md)
- Game-Design Specialist Roles: [Game Art Director](../agents/antigravity/agents/game-art-director.md), [Game Mechanics Designer](../agents/antigravity/agents/game-mechanics-designer.md), [Graphics Performance Engineer](../agents/antigravity/agents/graphics-performance-engineer.md)
