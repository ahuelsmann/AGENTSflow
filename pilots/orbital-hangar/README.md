# Orbital Maintenance Hangar — Blender 5.3.1 → Godot 4.7.2 Pilot

Standalone Phase 1 reference pilot verifying a reproducible, editable-source **Blender 5.3.1 → glTF 2.0 (`.glb`, 3-tier LODs) → Godot 4.7.2 Forward+ Vulkan** 3D asset workflow.

- **License:** MIT (100% repository-original geometry, shaders, and scripts)
- **Coordinate Convention:** `1 engine unit = 1 meter`, `+Y up` (glTF 2.0), grounded `min.Y = 0.0`
- **PBR Material Discipline:** Strict dielectric separation (`metallic = 0.0` on all painted ceramics, rubber, wall cladding, deck concrete, glazing, and emissives; `metallic = 0.85` exclusively on brushed steel, titanium, heat-tinted thruster alloy, and chrome hydraulic actuators)
- **Rendering Profile:** Godot 4.7.2 Forward+ Vulkan, AgX tone mapping, MSAA 2x, SSAO, subtle glow, zero VolumetricFog / SSIL / SDFGI, zero runtime primitive mesh hacks (`BoxMesh` / `CylinderMesh` / `SphereMesh`)
- **Total Binary Footprint:** **2.54 MB** combined (`928.2 KB` across 8 editable `.blend` sources + `1,667.6 KB` across 24 `.glb` LOD files)

---

## Directory Layout

```text
pilots/orbital-hangar/
├── asset-manifest.json                 # Machine-readable manifest (extents, tris, PBR, LODs, sizes)
├── baseline-evidence-summary.json      # Tracked compact baseline telemetry, hashes & validator proof
├── evidence-profile.json               # Render profile, 4 fixed cameras, 20s clip path & thresholds
├── README.md                           # Reproducible authoring & verification guide
├── blender/
│   ├── author_hangar_assets.py         # Reproducible Blender 5.3.1 headless authoring & LOD exporter
│   └── sources/                        # 8 editable .blend source files (LOD0 full detail)
├── scripts/
│   └── run_visual_evidence.py          # Automated capture, repeatability & broken-fixture validator
└── godot/
    ├── project.godot                   # Standalone Godot 4.7.2 Forward+ Vulkan project
    ├── assets/                         # 24 exported .glb files (8 assets × LOD0 / LOD1 / LOD2)
    ├── scenes/
    │   └── HangarPilot.tscn            # 25×15 m hangar assembly, lighting, fixed & path cameras
    ├── scripts/
    │   └── CapturePilot.gd             # Deterministic 1920×1080 capture, clip & telemetry harness
    └── shaders/
        └── orbital_sky.gdshader        # Procedural orbital planetary limb & pinpoint starfield sky
```

---

## Asset Inventory & 3-Tier LOD Table

All assets are authored in `blender/author_hangar_assets.py`, saved as editable `.blend` files in `blender/sources/`, and exported as glTF 2.0 `.glb` files in `godot/assets/`.

| Asset ID | Category | Editable `.blend` Source | Extents (`W × H × D` m) | `LOD0` Tris | `LOD1` Tris | `LOD2` Tris | Primary PBR Summary | License |
| :--- | :--- | :--- | :---: | ---: | ---: | ---: | :--- | :---: |
| `hero_maintenance_tug` | Hero | `blender/sources/hero_maintenance_tug.blend` | `3.33 × 2.54 × 5.69` | 6,444 | 3,222 | 1,416 | Ceramic white, safety amber, glazed canopy (`M=0.0`); gunmetal, titanium, chrome, thruster alloy (`M=0.85`) | MIT |
| `struct_hangar_bay` | Structural | `blender/sources/struct_hangar_bay.blend` | `25.60 × 8.94 × 15.83` | 4,160 | 2,162 | 1,080 | Light/dark wall cladding, safety amber, warm luminaires (`M=0.0`); gunmetal arches (`M=0.85`) | MIT |
| `struct_gantry_truss` | Structural | `blender/sources/struct_gantry_truss.blend` | `23.76 × 1.35 × 2.05` | 3,156 | 1,578 | 756 | Safety amber hoist & top chord (`M=0.0`); gunmetal Warren truss, titanium drum (`M=0.85`) | MIT |
| `struct_deck_plate` | Structural | `blender/sources/struct_deck_plate.blend` | `4.96 × 0.12 × 4.96` | 660 | 362 | 184 | Matte deck coating & lane stripes (`M=0.0`); gunmetal perimeter, titanium tie-downs (`M=0.85`) | MIT |
| `equip_tool_rack` | Equipment | `blender/sources/equip_tool_rack.blend` | `2.18 × 1.85 × 0.78` | 1,288 | 644 | 322 | Safety amber chest, rubber casters, pegboard (`M=0.0`); gunmetal frame, titanium tools (`M=0.85`) | MIT |
| `equip_coolant_pod` | Equipment | `blender/sources/equip_coolant_pod.blend` | `1.62 × 1.51 × 1.15` | 1,516 | 758 | 362 | Safety amber roll cage, cyan readout (`M=0.0`); titanium pressure tanks, gunmetal skids (`M=0.85`) | MIT |
| `equip_console_station` | Equipment | `blender/sources/equip_console_station.blend` | `1.78 × 1.65 × 0.88` | 540 | 270 | 134 | Hull slate, ceramic cheeks, cyan screens (`M=0.0`); gunmetal base & deck (`M=0.85`) | MIT |
| `equip_safety_bollard` | Equipment | `blender/sources/equip_safety_bollard.blend` | `0.45 × 1.03 × 0.45` | 352 | 192 | 104 | Safety amber body, rubber collar, amber cap (`M=0.0`); gunmetal baseplate (`M=0.85`) | MIT |

---

## Reproducible Operator Workflow

### 1. Re-Author `.blend` Sources & Re-Export `.glb` LODs (Blender 5.3.1)

Run from the repository root (PowerShell):

```powershell
& "C:\Program Files\Blender Foundation\Blender 5.3\blender.exe" `
  --background `
  --python "pilots/orbital-hangar/blender/author_hangar_assets.py"
```

This deterministically regenerates all 8 `.blend` files under `pilots/orbital-hangar/blender/sources/`, all 24 `.glb` LOD files under `pilots/orbital-hangar/godot/assets/`, and updates `pilots/orbital-hangar/asset-manifest.json`.

### 2. Import Assets & Render Deterministic 1920×1080 Shots (Godot 4.7.2 Mono Console)

Locate the Godot 4.7.2 Mono console executable (for example under `%LOCALAPPDATA%\Microsoft\WinGet\Packages\GodotEngine.GodotEngine.Mono*\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe`):

```powershell
$godot = (Get-ChildItem -Path "$env:LOCALAPPDATA\Microsoft\WinGet\Packages\GodotEngine.GodotEngine.Mono*" `
  -Recurse -Filter "Godot_v*_mono_win64_console.exe" | Select-Object -First 1 -ExpandProperty FullName)
$proj  = "pilots/orbital-hangar/godot"

# 1. Headless asset import into local .godot/ cache
& $godot --headless --path $proj --import --quit

# 2. Render 1920x1080 hero close-up + telemetry
& $godot --path $proj -- --shot=close --out="pilot-hangar-close.png"

# 3. Render 1920x1080 wide hangar establishing vista + telemetry
& $godot --path $proj -- --shot=wide --out="pilot-hangar-wide.png"
```

### 3. Automated Repeatable Visual Evidence & Technical Validator (`#112`)

Run the end-to-end capture and validation harness (pure Python 3 stdlib with optional Pillow acceleration; zero external `ffmpeg` dependency via Godot's built-in `--write-movie`):

```powershell
# Full capture + Run 2 repeatability + broken-fixture negative test + manifest generation
python pilots/orbital-hangar/scripts/run_visual_evidence.py `
  --out-dir pilots/orbital-hangar/evidence-out `
  --summary-out pilots/orbital-hangar/baseline-evidence-summary.json

# Re-validate existing captures without re-launching Godot
python pilots/orbital-hangar/scripts/run_visual_evidence.py `
  --out-dir pilots/orbital-hangar/evidence-out `
  --validate-only
```

Generated outputs in `pilots/orbital-hangar/evidence-out/` (git-ignored):
- **4 Fixed 1920×1080 PNG Presets:** `pilot-hangar-close.png`, `pilot-hangar-wide.png`, `pilot-hangar-elevated.png`, `pilot-hangar-portal.png`
- **20-Second 1080p Scripted Camera Clip:** `pilot-hangar-20s.avi` (30 FPS × 20.0s = 600 frames sweeping wide establishing → hero maintenance tug → gantry/equipment → orbital portal vista)
- **Repeatability Run 2:** `repeat-run2/pilot-hangar-{close,wide}.png` verified for exact dimensions and pixel MAE `<= 1.5` (observed `0.0` MAE)
- **Broken-Fixture Negative Test:** `pilot-hangar-broken-wide.png` (`--fixture=broken` hides the hero tug and key lights; validator confirms detection with MAE `> 8.0` and luminance drop)
- **Machine-Readable Reports:** `visual-evidence-report.json` and schema-compliant `evidence-manifest.json` (`docs/schemas/evidence-manifest.schema.json`)

---

## Reference Telemetry & Visual Gate (Godot 4.7.2 Forward+ Vulkan, 1920×1080, MSAA 2x, AgX)

Measured on AMD Radeon 860M iGPU:

| Shot Preset | Resolution | Live FPS | Avg Frame Time | Draw Calls | Visible Primitives (Tris) | VRAM |
| :--- | :---: | ---: | ---: | ---: | ---: | ---: |
| `--shot=close` | `1920×1080` | `104.6` | `9.56 ms` | `184` | `73,964` | `302.1 MB` |
| `--shot=wide` | `1920×1080` | `108.6` | `9.21 ms` | `231` | `96,592` | `302.1 MB` |

**Cold-Eye 1–5 Rubric Verification:**
- **Color Harmony:** `5/5` (warm tungsten / safety-amber key vs cool cosmic blue-slate fill under AgX)
- **Scale / Proportion:** `5/5` (`1 unit = 1 m`, `+Y up`, grounded `min.Y = 0.0`, zero floating or clipping assets)
- **PBR / Style Consistency:** `5/5` (`metallic = 0.0` on all dielectrics, `0.85` on metals only, 3-tier LODs, zero runtime primitive hacks)
- **Silhouette / Focal Point:** `5/5` (unmistakable hero maintenance tug focal point + 3-plane depth to open space portal)
- **Breathing Room (`35–45%`):** `5/5` (~40% open negative deck & orbital space, zero intersecting bounding boxes)
