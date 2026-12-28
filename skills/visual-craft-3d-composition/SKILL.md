---
name: visual-craft-3d-composition
description: Optional 3D-Artist Visual-Craft domain skill for 3D and game workspaces enforcing composition, metric scale, 35-45% negative space, color/light harmony, PBR/stylized material discipline, and mandatory maintainer-protection gates.
---

# Visual-Craft 3D Composition (`AGENTSflow` Optional Gaming / 3D Domain Skill)

## Scope & Activation Policy

- **Optional Domain Skill:** Activate this skill **only** in 3D, Godot, Unreal, Unity, or visual-game workspaces (e.g., strategy, city-builder, or 3D simulation projects).
- **Zero Burden on Non-Gaming Repos:** Non-gaming repositories (such as backend services, desktop control apps, fintech/trading platforms, CLI tools, or web-dashboard repos) MUST NOT load or enforce this skill.
- **When Active:** Apply this skill during visual slice planning, asset intake, scene assembly, `cross-family-reviewer` visual gates, and `system-auditor` / `game-art-director` Cold-Eye passes.

---

## 1. Komposition & Blickführung (Composition & Visual Flow)

- **Foreground / Midground / Background Hierarchy:** Every camera view and diorama must establish a readable 3-plane depth hierarchy using atmospheric perspective, value separation, and framing elements.
- **Single Primary Focal Point:** Each scene or showcase frame must have **one** unmistakable primary focal point (landmark, hero unit, or active hub) supported by secondary details that lead the eye toward it—never competing focal chaos.
- **Crisp Silhouette Readability:** All gameplay-critical assets (buildings, units, landmarks, resources) must remain instantaneously distinguishable by silhouette alone at standard gameplay camera distance and elevation.

## 2. Proportion & Maßstabs-Treue (Proportion & Metric Scale Fidelity)

- **Metric Scale Normalization (`1 unit = 1m`):** Normalize all world geometry, props, architecture, and characters to `1 engine unit = 1 meter` unless an explicit project ADR defines a strategic-map scale factor.
- **Upright Y-Up & Grounded Pivot (`min.Y = 0.0`):** Every imported `.glb` / `.gltf` mesh must be oriented upright (`+Y` up), face its canonical forward axis, and have its bounding-box base grounded at `min.Y = 0.0` (zero floating assets, zero unintended half-buried foundations).
- **Hero-to-Environment Proportions:** Maintain consistent human-doorway, road-width, foliage-canopy, and vehicle/unit ratios across adjacent tiles and structures so no asset reads as a miniature toy or oversized monolith unless narratively intended.

## 3. Freiraum / Negative Space (`35–45%` Rule)

- **Mandatory Breathing Room (`35–45%`):** Reserve **35–45%** of the visible gameplay viewport and composition frame as calm, low-frequency negative space (open terrain, water, sky, plazas, fields) so the player's eye can rest and parse state instantly.
- **Zero Intersecting Bounding Boxes:** Props, buildings, trees, and terrain decals MUST NOT clip through each other's bounding boxes or intrude into walkable/drivable clearance lanes.
- **Anti-Theme-Park Landmark Spacing:** Respect geographic and biome plausibility. Never pack contrasting wonders, monuments, or incompatible biomes side-by-side like a theme park; separate distinct cultural or ecological zones with natural transition buffers.

## 4. Farb-Harmonie & Licht-Disziplin (Color Harmony & Lighting Discipline)

- **Warm-Key vs. Cool-Shadow Harmony:** Anchor directional lighting with a disciplined temperature split (e.g., warm sun key light against cool sky/ambient shadow fill) to preserve depth, form readability, and visual calm.
- **Locked `style_tag` & `art-bible.lock.json` Bounds:** Enforce the workspace's locked `style_tag` and `art-bible.lock.json` constraints on albedo luminance, saturation ceilings, and palette anchors. Reject oversaturated neon leaks or crushed-black albedos.
- **Strict Zero-Leakage Between Visual Styles:** Never mix incompatible visual languages in the same scene (e.g., photorealistic scanned PBR next to flat-shaded low-poly cartoons). Every asset entering a scene must pass style-lock parity against the active Art Bible.

## 5. Material-Disziplin (PBR & Stylized)

- **Reject Dielectric Metallic Leaks:** Non-metallic / dielectric materials (stone, wood, plaster, soil, foliage, cloth) MUST have `metallicFactor == 0.0`. Reject any dielectric asset with `metallicFactor > 0.0`.
- **Consistent Roughness & Texel Density:** Calibrate roughness maps to believable surface responses (avoid uniform plastic sheen) and keep texel density consistent across neighboring hero buildings, terrain, and props.
- **Mandatory 3-Tier LODs (`LOD0 / LOD1 / LOD2`):** Every visible 3D asset intended for gameplay scenes must ship with verified 3-tier LODs (`LOD0` close-up, `LOD1` mid-distance, `LOD2` far/strategic) within the project's draw-call and triangle budgets.
- **Hard Ban on Runtime Geometric Primitive Hacks:** Never construct visible props, buildings, trees, or foliage using C# or GDScript runtime primitive hacks (`BoxMesh`, `CylinderMesh`, `SphereMesh`, `PrismMesh`, or procedural `ArrayMesh` placeholder boxes). Visible assets must come from headless Blender pipelines, vetted CC0 1.0 `.glb` packs, or QC-gated 3D asset sources. *(Debug collision gizmos hidden in production builds are the only exception.)*

## 6. Verbindliche Maintainer-Schutzregeln (Mandatory Maintainer-Protection Rules)

These three rules are **hard, non-negotiable gates** distilled from prior 3D/game iterations:

1. **In-Engine Only (Zero AI Concept Art as Proof):**
   - Never present AI-generated concept art (e.g., Nano Banana images, static mockups, or paint-overs) to the maintainer as proof of implementation or progress previews.
   - All visual previews and gate evidence MUST be real, reproducible **in-engine renders** or scripted camera captures accompanied by commit SHA, scene path, camera preset, and runtime telemetry (FPS / frame-time / draw calls).
2. **No Half-Baked Previews (Mandatory `1–5` Cold-Eye Rubric):**
   - Before presenting any visual slice to the maintainer or merging to `main`, run an internal **Cold-Eye Visual Gate** scoring all 5 axes on a `1–5` scale:
     1. **Color Harmony** (palette lock, warm-key/cool-shadow balance, zero style leakage)
     2. **Scale** (`1 unit = 1m`, grounded `min.Y = 0.0`, hero-to-environment proportions)
     3. **PBR / Style Consistency** (`metallicFactor == 0.0` on dielectrics, roughness/texel parity, 3-tier LODs, zero primitive hacks)
     4. **Silhouette** (single focal point, 3-plane depth, readable at gameplay camera distance)
     5. **Breathing Room** (`35–45%` negative space, zero intersecting bounding boxes, anti-theme-park spacing)
   - **Hard Block:** **Any single axis score `< 4` immediately blocks maintainer presentation and merge.** Fix the failing axis in-engine and re-capture evidence before re-scoring.
3. **Ideen-Parkplatz (`bus_ideas`):**
   - Never bloat an active visual wave with spontaneous mid-wave feature ideas or scope creep.
   - Capture every mid-wave creative impulse immediately in `SwarmBus` via `bus_ideas` (with short title, rationale, and target wave) and keep the active slice strictly focused on finishing its visual gate cleanly.

---

## Cold-Eye Gate Evidence Output

When completing a visual gate under this skill, return a structured evidence block referencing:
- **Commit SHA & Scene / Camera Preset** (in-engine capture path + reproducible telemetry).
- **Style Lock Check:** Active `style_tag` / `art-bible.lock.json` verification status.
- **Asset Hygiene Check:** Metric scale, `min.Y = 0.0`, dielectric `metallicFactor == 0.0`, 3-tier LODs, zero runtime primitive hacks.
- **Cold-Eye Rubric Scores (`1–5`):** `Color Harmony`, `Scale`, `PBR/Style Consistency`, `Silhouette`, `Breathing Room` — plus explicit `PASS` (all `>= 4`) or `BLOCKED` (any `< 4`, naming the exact defects to fix before maintainer preview).
