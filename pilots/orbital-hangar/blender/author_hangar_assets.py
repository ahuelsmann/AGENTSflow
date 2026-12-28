"""Reproducible headless Blender 5.3.1 authoring script for the Orbital Maintenance Hangar pilot.

Generates editable .blend source files and 3-tier glTF 2.0 (.glb) LODs (LOD0, LOD1, LOD2)
with metric scale (1 unit = 1 m), +Y up on glTF export, grounded min.Y = 0.0, strict PBR
dielectric metallic discipline (metallic == 0.0 on all non-metals), and updates
../asset-manifest.json with measured extents, triangle counts, and file sizes.

Usage:
    blender --background --python author_hangar_assets.py
"""

from __future__ import annotations

import json
import math
import os
from pathlib import Path
from typing import Dict, List, Tuple

import bmesh
import bpy
from mathutils import Euler, Matrix, Vector


SCRIPT_DIR = Path(__file__).resolve().parent
PILOT_ROOT = SCRIPT_DIR.parent
BLEND_DIR = SCRIPT_DIR / "sources"
GLB_DIR = PILOT_ROOT / "godot" / "assets"
MANIFEST_PATH = PILOT_ROOT / "asset-manifest.json"


# ---------------------------------------------------------------------------
# PBR Material Palette (Warm-Key / Cool-Shadow Industrial Harmony)
# Strict discipline: ALL dielectrics have metallic = 0.0.
# ---------------------------------------------------------------------------
MATERIAL_SPECS: Dict[str, Dict[str, object]] = {
    "Mat_CeramicWhite": {
        "base_color": (0.78, 0.76, 0.72, 1.0),
        "metallic": 0.0,
        "roughness": 0.42,
        "role": "dielectric_painted_ceramic",
    },
    "Mat_SafetyAmber": {
        "base_color": (0.82, 0.44, 0.08, 1.0),
        "metallic": 0.0,
        "roughness": 0.38,
        "role": "dielectric_safety_paint",
    },
    "Mat_HullSlate": {
        "base_color": (0.20, 0.24, 0.30, 1.0),
        "metallic": 0.0,
        "roughness": 0.50,
        "role": "dielectric_composite_hull",
    },
    "Mat_DeckConcrete": {
        "base_color": (0.14, 0.16, 0.19, 1.0),
        "metallic": 0.0,
        "roughness": 0.74,
        "role": "dielectric_deck_coating",
    },
    "Mat_DeckLaneYellow": {
        "base_color": (0.74, 0.52, 0.12, 1.0),
        "metallic": 0.0,
        "roughness": 0.55,
        "role": "dielectric_deck_marking",
    },
    "Mat_RubberTrim": {
        "base_color": (0.06, 0.065, 0.072, 1.0),
        "metallic": 0.0,
        "roughness": 0.85,
        "role": "dielectric_rubber",
    },
    "Mat_WallPanelLight": {
        "base_color": (0.56, 0.59, 0.63, 1.0),
        "metallic": 0.0,
        "roughness": 0.58,
        "role": "dielectric_wall_cladding",
    },
    "Mat_WallPanelDark": {
        "base_color": (0.17, 0.20, 0.25, 1.0),
        "metallic": 0.0,
        "roughness": 0.62,
        "role": "dielectric_wall_cladding",
    },
    "Mat_CanopyGlass": {
        "base_color": (0.04, 0.08, 0.12, 1.0),
        "metallic": 0.0,
        "roughness": 0.08,
        "ior": 1.52,
        "role": "dielectric_glazing",
    },
    "Mat_ScreenCyan": {
        "base_color": (0.06, 0.22, 0.28, 1.0),
        "metallic": 0.0,
        "roughness": 0.18,
        "emission_color": (0.18, 0.68, 0.84, 1.0),
        "emission_strength": 1.4,
        "role": "dielectric_emissive_display",
    },
    "Mat_BeaconAmber": {
        "base_color": (0.95, 0.55, 0.14, 1.0),
        "metallic": 0.0,
        "roughness": 0.18,
        "emission_color": (1.0, 0.58, 0.16, 1.0),
        "emission_strength": 3.2,
        "role": "dielectric_emissive_beacon",
    },
    "Mat_LightWarm": {
        "base_color": (0.98, 0.90, 0.78, 1.0),
        "metallic": 0.0,
        "roughness": 0.24,
        "emission_color": (1.0, 0.84, 0.62, 1.0),
        "emission_strength": 3.6,
        "role": "dielectric_emissive_luminaire",
    },
    "Mat_GunmetalSteel": {
        "base_color": (0.34, 0.37, 0.42, 1.0),
        "metallic": 0.85,
        "roughness": 0.34,
        "role": "metal_structural_steel",
    },
    "Mat_BrushedTitanium": {
        "base_color": (0.58, 0.61, 0.65, 1.0),
        "metallic": 0.85,
        "roughness": 0.30,
        "role": "metal_brushed_titanium",
    },
    "Mat_ThrusterAlloy": {
        "base_color": (0.30, 0.25, 0.22, 1.0),
        "metallic": 0.85,
        "roughness": 0.32,
        "role": "metal_heat_tinted_alloy",
    },
    "Mat_ChromePiston": {
        "base_color": (0.78, 0.80, 0.82, 1.0),
        "metallic": 0.85,
        "roughness": 0.16,
        "role": "metal_polished_actuator",
    },
}


# ---------------------------------------------------------------------------
# Scene & Mesh Utilities
# ---------------------------------------------------------------------------
def reset_scene() -> None:
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.unit_settings.scale_length = 1.0


def build_materials() -> Dict[str, bpy.types.Material]:
    mats: Dict[str, bpy.types.Material] = {}
    for name, spec in MATERIAL_SPECS.items():
        mat = bpy.data.materials.new(name=name)
        if mat.node_tree is None:
            mat.use_nodes = True
        nodes = mat.node_tree.nodes
        bsdf = nodes.get("Principled BSDF")
        if bsdf is None:
            bsdf = nodes.new("ShaderNodeBsdfPrincipled")
        bsdf.inputs["Base Color"].default_value = spec["base_color"]
        bsdf.inputs["Metallic"].default_value = float(spec["metallic"])
        bsdf.inputs["Roughness"].default_value = float(spec["roughness"])
        if "ior" in spec and "IOR" in bsdf.inputs:
            bsdf.inputs["IOR"].default_value = float(spec["ior"])
        if "emission_color" in spec and "Emission Color" in bsdf.inputs:
            bsdf.inputs["Emission Color"].default_value = spec["emission_color"]
            bsdf.inputs["Emission Strength"].default_value = float(spec["emission_strength"])
        mats[name] = mat
    return mats


def create_mesh_object(
    name: str,
    bm: bmesh.types.BMesh,
    material: bpy.types.Material,
    parent: bpy.types.Object | None = None,
    smooth: bool = False,
) -> bpy.types.Object:
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()

    if smooth:
        for poly in mesh.polygons:
            poly.use_smooth = True

    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    obj.data.materials.append(material)
    if parent is not None:
        obj.parent = parent
    return obj


def add_beveled_box(
    name: str,
    size: Tuple[float, float, float],
    center: Tuple[float, float, float],
    material: bpy.types.Material,
    bevel: float = 0.03,
    segments: int = 2,
    rotation: Tuple[float, float, float] = (0.0, 0.0, 0.0),
    parent: bpy.types.Object | None = None,
) -> bpy.types.Object:
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    scale_mat = Matrix.Diagonal((size[0], size[1], size[2], 1.0))
    bmesh.ops.transform(bm, matrix=scale_mat, verts=bm.verts)
    if bevel > 0.0:
        max_b = min(size[0], size[1], size[2]) * 0.35
        b = min(bevel, max_b)
        bmesh.ops.bevel(
            bm,
            geom=list(bm.edges),
            offset=b,
            segments=segments,
            affect="EDGES",
            clamp_overlap=True,
        )
    rot_mat = Euler(rotation, "XYZ").to_matrix().to_4x4()
    trans_mat = Matrix.Translation(Vector(center))
    bmesh.ops.transform(bm, matrix=trans_mat @ rot_mat, verts=bm.verts)
    return create_mesh_object(name, bm, material, parent=parent, smooth=False)


def add_cylinder(
    name: str,
    radius1: float,
    radius2: float,
    depth: float,
    center: Tuple[float, float, float],
    material: bpy.types.Material,
    segments: int = 20,
    rotation: Tuple[float, float, float] = (0.0, 0.0, 0.0),
    cap_ends: bool = True,
    bevel_caps: float = 0.0,
    parent: bpy.types.Object | None = None,
    smooth: bool = True,
) -> bpy.types.Object:
    bm = bmesh.new()
    bmesh.ops.create_cone(
        bm,
        cap_ends=cap_ends,
        cap_tris=False,
        segments=segments,
        radius1=radius1,
        radius2=radius2,
        depth=depth,
    )
    if bevel_caps > 0.0 and cap_ends:
        cap_edges = [
            e for e in bm.edges
            if len(e.link_faces) == 2
            and abs(e.verts[0].co.z - e.verts[1].co.z) < 1e-4
        ]
        if cap_edges:
            bmesh.ops.bevel(
                bm,
                geom=cap_edges,
                offset=min(bevel_caps, min(radius1, radius2, depth) * 0.25),
                segments=2,
                affect="EDGES",
                clamp_overlap=True,
            )
    rot_mat = Euler(rotation, "XYZ").to_matrix().to_4x4()
    trans_mat = Matrix.Translation(Vector(center))
    bmesh.ops.transform(bm, matrix=trans_mat @ rot_mat, verts=bm.verts)
    return create_mesh_object(name, bm, material, parent=parent, smooth=smooth)


def add_extruded_profile_x(
    name: str,
    yz_points: List[Tuple[float, float]],
    x_min: float,
    x_max: float,
    material: bpy.types.Material,
    bevel: float = 0.025,
    parent: bpy.types.Object | None = None,
) -> bpy.types.Object:
    """Create a solid prism extruded along X from a 2D (y, z) polygon."""
    bm = bmesh.new()
    v_back = [bm.verts.new((x_min, y, z)) for (y, z) in yz_points]
    v_front = [bm.verts.new((x_max, y, z)) for (y, z) in yz_points]
    bm.faces.new(list(reversed(v_back)))
    bm.faces.new(v_front)
    n = len(yz_points)
    for i in range(n):
        j = (i + 1) % n
        bm.faces.new([v_back[i], v_back[j], v_front[j], v_front[i]])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    if bevel > 0.0:
        bmesh.ops.bevel(
            bm,
            geom=list(bm.edges),
            offset=bevel,
            segments=2,
            affect="EDGES",
            clamp_overlap=True,
        )
    return create_mesh_object(name, bm, material, parent=parent, smooth=False)


def add_extruded_profile_y(
    name: str,
    xz_points: List[Tuple[float, float]],
    y_min: float,
    y_max: float,
    material: bpy.types.Material,
    bevel: float = 0.025,
    parent: bpy.types.Object | None = None,
) -> bpy.types.Object:
    """Create a solid prism extruded along Y from a 2D (x, z) polygon."""
    bm = bmesh.new()
    v_back = [bm.verts.new((x, y_min, z)) for (x, z) in xz_points]
    v_front = [bm.verts.new((x, y_max, z)) for (x, z) in xz_points]
    bm.faces.new(v_back)
    bm.faces.new(list(reversed(v_front)))
    n = len(xz_points)
    for i in range(n):
        j = (i + 1) % n
        bm.faces.new([v_back[i], v_front[i], v_front[j], v_back[j]])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    if bevel > 0.0:
        bmesh.ops.bevel(
            bm,
            geom=list(bm.edges),
            offset=bevel,
            segments=2,
            affect="EDGES",
            clamp_overlap=True,
        )
    return create_mesh_object(name, bm, material, parent=parent, smooth=False)


def add_beam_between(
    name: str,
    p0: Tuple[float, float, float],
    p1: Tuple[float, float, float],
    thickness: float,
    material: bpy.types.Material,
    bevel: float = 0.01,
    parent: bpy.types.Object | None = None,
) -> bpy.types.Object:
    v0 = Vector(p0)
    v1 = Vector(p1)
    delta = v1 - v0
    length = delta.length
    mid = (v0 + v1) * 0.5
    quat = delta.normalized().to_track_quat("Z", "Y")
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    bmesh.ops.transform(
        bm,
        matrix=Matrix.Diagonal((thickness, thickness, length, 1.0)),
        verts=bm.verts,
    )
    if bevel > 0.0:
        bmesh.ops.bevel(
            bm,
            geom=list(bm.edges),
            offset=min(bevel, thickness * 0.25),
            segments=1,
            affect="EDGES",
            clamp_overlap=True,
        )
    bmesh.ops.transform(
        bm,
        matrix=Matrix.Translation(mid) @ quat.to_matrix().to_4x4(),
        verts=bm.verts,
    )
    return create_mesh_object(name, bm, material, parent=parent, smooth=False)


def normalize_and_ground_objects(objs: List[bpy.types.Object]) -> Tuple[Vector, Vector]:
    """Shift all mesh vertices so world min.Z == 0.0 (which becomes min.Y == 0.0 in glTF Y-up)
    and return (min_corner, max_corner) in Blender coordinates."""
    depsgraph = bpy.context.evaluated_depsgraph_get()
    min_co = Vector((1e9, 1e9, 1e9))
    max_co = Vector((-1e9, -1e9, -1e9))
    for obj in objs:
        if obj.type != "MESH":
            continue
        eval_obj = obj.evaluated_get(depsgraph)
        mesh = eval_obj.to_mesh()
        for v in mesh.vertices:
            w = eval_obj.matrix_world @ v.co
            min_co.x = min(min_co.x, w.x)
            min_co.y = min(min_co.y, w.y)
            min_co.z = min(min_co.z, w.z)
            max_co.x = max(max_co.x, w.x)
            max_co.y = max(max_co.y, w.y)
            max_co.z = max(max_co.z, w.z)
        eval_obj.to_mesh_clear()

    z_shift = -min_co.z
    if abs(z_shift) > 1e-6:
        for obj in objs:
            if obj.parent is None:
                obj.location.z += z_shift
        bpy.context.view_layer.update()
        min_co.z = 0.0
        max_co.z += z_shift

    return min_co, max_co


def join_objects(name: str, objs: List[bpy.types.Object]) -> bpy.types.Object:
    """Join a list of mesh objects into a single clean multi-material mesh object."""
    bpy.ops.object.select_all(action="DESELECT")
    mesh_objs = [o for o in objs if o.type == "MESH"]
    for o in mesh_objs:
        o.select_set(True)
    bpy.context.view_layer.objects.active = mesh_objs[0]
    if len(mesh_objs) > 1:
        bpy.ops.object.join()
    joined = bpy.context.view_layer.objects.active
    joined.name = name
    joined.data.name = f"{name}_Mesh"
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    return joined


def count_triangles(obj: bpy.types.Object) -> int:
    depsgraph = bpy.context.evaluated_depsgraph_get()
    eval_obj = obj.evaluated_get(depsgraph)
    mesh = eval_obj.to_mesh()
    mesh.calc_loop_triangles()
    tris = len(mesh.loop_triangles)
    eval_obj.to_mesh_clear()
    return tris


def export_lod_set(
    asset_id: str,
    root_obj: bpy.types.Object,
    lod1_ratio: float,
    lod2_ratio: float,
) -> Dict[str, object]:
    """Save editable .blend and export LOD0, LOD1, LOD2 .glb files."""
    BLEND_DIR.mkdir(parents=True, exist_ok=True)
    GLB_DIR.mkdir(parents=True, exist_ok=True)

    # Save clean editable .blend source (LOD0 full detail)
    blend_path = BLEND_DIR / f"{asset_id}.blend"
    bpy.ops.wm.save_as_mainfile(filepath=str(blend_path), compress=True)

    # Compute exact glTF Y-up metric extents from Blender Z-up
    # Blender (X, Y, Z) -> glTF (X, Z, -Y)
    bbox = [root_obj.matrix_world @ Vector(c) for c in root_obj.bound_box]
    xs = [p.x for p in bbox]
    ys = [p.y for p in bbox]
    zs = [p.z for p in bbox]
    extents_m = {
        "width_x": round(max(xs) - min(xs), 3),
        "height_y": round(max(zs) - min(zs), 3),
        "depth_z": round(max(ys) - min(ys), 3),
        "min_y": round(min(zs), 4),
    }

    materials_used = []
    for mat in root_obj.data.materials:
        if mat is not None and mat.name in MATERIAL_SPECS:
            spec = MATERIAL_SPECS[mat.name]
            materials_used.append({
                "name": mat.name,
                "metallic": spec["metallic"],
                "roughness": spec["roughness"],
                "role": spec["role"],
            })

    lods_info: Dict[str, Dict[str, object]] = {}
    lod_specs = [
        ("LOD0", None),
        ("LOD1", lod1_ratio),
        ("LOD2", lod2_ratio),
    ]

    for lod_name, ratio in lod_specs:
        bpy.ops.object.select_all(action="DESELECT")
        root_obj.select_set(True)
        bpy.context.view_layer.objects.active = root_obj

        mod = None
        if ratio is not None:
            mod = root_obj.modifiers.new(name=f"Decimate_{lod_name}", type="DECIMATE")
            mod.decimate_type = "COLLAPSE"
            mod.ratio = ratio
            mod.use_collapse_triangulate = True
            bpy.context.view_layer.update()

        tris = count_triangles(root_obj)
        glb_path = GLB_DIR / f"{asset_id}_{lod_name.lower()}.glb"

        bpy.ops.export_scene.gltf(
            filepath=str(glb_path),
            export_format="GLB",
            use_selection=True,
            export_apply=True,
            export_yup=True,
            export_materials="EXPORT",
            export_normals=True,
            export_tangents=False,
            export_texcoords=True,
        )

        if mod is not None:
            root_obj.modifiers.remove(mod)
            bpy.context.view_layer.update()

        lods_info[lod_name] = {
            "glb": f"godot/assets/{asset_id}_{lod_name.lower()}.glb",
            "triangles": tris,
            "size_bytes": glb_path.stat().st_size,
        }

    return {
        "id": asset_id,
        "blend_source": f"blender/sources/{asset_id}.blend",
        "blend_size_bytes": blend_path.stat().st_size,
        "extents_m": extents_m,
        "orientation": "+Y up, grounded min.Y = 0.0, 1 unit = 1 m",
        "license": "MIT",
        "materials": materials_used,
        "lods": lods_info,
    }


# ---------------------------------------------------------------------------
# 1. HERO ASSET: hero_maintenance_tug (~5.2 x 3.2 x 2.4 m)
# Forward direction in Blender: +Y (maps to -Z in Godot)
# ---------------------------------------------------------------------------
def build_hero_maintenance_tug(mats: Dict[str, bpy.types.Material]) -> List[bpy.types.Object]:
    objs: List[bpy.types.Object] = []

    # 1. Landing skids & shock-absorbing legs (grounded at Z = 0.0)
    for sx in (-1.18, 1.18):
        # Main skid runner (rubber pad + gunmetal rail)
        objs.append(add_beveled_box(
            f"SkidPad_{sx}", (0.26, 2.75, 0.07), (sx, -0.05, 0.035),
            mats["Mat_RubberTrim"], bevel=0.015,
        ))
        objs.append(add_beveled_box(
            f"SkidRail_{sx}", (0.20, 2.65, 0.11), (sx, -0.05, 0.125),
            mats["Mat_GunmetalSteel"], bevel=0.02,
        ))
        # Front & rear angled upturned ski tips
        objs.append(add_beveled_box(
            f"SkidTipF_{sx}", (0.20, 0.36, 0.10), (sx, 1.38, 0.21),
            mats["Mat_GunmetalSteel"], bevel=0.018, rotation=(0.48, 0.0, 0.0),
        ))
        objs.append(add_beveled_box(
            f"SkidTipR_{sx}", (0.20, 0.32, 0.10), (sx, -1.48, 0.20),
            mats["Mat_GunmetalSteel"], bevel=0.018, rotation=(-0.45, 0.0, 0.0),
        ))
        # Twin angled hydraulic landing struts per side
        for sy in (-0.82, 0.72):
            objs.append(add_beam_between(
                f"StrutOuter_{sx}_{sy}",
                (sx, sy, 0.16), (sx * 0.74, sy, 0.62),
                0.10, mats["Mat_GunmetalSteel"], bevel=0.015,
            ))
            objs.append(add_beam_between(
                f"StrutPiston_{sx}_{sy}",
                (sx * 0.90, sy, 0.34), (sx * 0.78, sy, 0.56),
                0.06, mats["Mat_ChromePiston"], bevel=0.008,
            ))

    # 2. Lower armored structural spine / chassis frame
    objs.append(add_beveled_box(
        "ChassisCore", (1.96, 3.65, 0.44), (0.0, -0.10, 0.72),
        mats["Mat_GunmetalSteel"], bevel=0.05,
    ))
    objs.append(add_beveled_box(
        "UnderbellyKeel", (1.35, 3.10, 0.18), (0.0, -0.12, 0.46),
        mats["Mat_HullSlate"], bevel=0.04,
    ))
    # Forward heavy rubber-faced docking bumper
    objs.append(add_beveled_box(
        "FrontBumperFrame", (2.10, 0.26, 0.30), (0.0, 1.82, 0.74),
        mats["Mat_GunmetalSteel"], bevel=0.03,
    ))
    objs.append(add_beveled_box(
        "FrontBumperRubber", (1.88, 0.12, 0.20), (0.0, 1.98, 0.74),
        mats["Mat_RubberTrim"], bevel=0.025,
    ))

    # 3. Sculpted chamfered main ceramic-white hull (extruded side profile along X)
    hull_profile_yz = [
        (-1.85, 0.86),
        (1.62, 0.86),
        (1.82, 1.12),
        (1.42, 1.82),
        (0.55, 2.08),
        (-1.55, 2.04),
        (-1.95, 1.62),
    ]
    objs.append(add_extruded_profile_x(
        "MainHullCeramic", hull_profile_yz, -1.04, 1.04,
        mats["Mat_CeramicWhite"], bevel=0.07,
    ))

    # Side sculpted armor cheek pods (warm ceramic + safety amber stripes)
    for sx in (-1.0, 1.0):
        objs.append(add_beveled_box(
            f"SidePodUpper_{sx}", (0.36, 2.55, 0.76), (sx * 1.18, -0.22, 1.38),
            mats["Mat_CeramicWhite"], bevel=0.05,
        ))
        # Crisp safety-amber identification stripe along flank
        objs.append(add_beveled_box(
            f"SafetyStripe_{sx}", (0.39, 1.85, 0.17), (sx * 1.18, -0.18, 1.48),
            mats["Mat_SafetyAmber"], bevel=0.02,
        ))
        # Structural vertical hull ribs & grab rails for crisp close-up surface breakup
        for ry in (-1.05, 0.05, 0.82):
            objs.append(add_beveled_box(
                f"SideRib_{sx}_{ry}", (0.40, 0.08, 0.72), (sx * 1.18, ry, 1.38),
                mats["Mat_HullSlate"], bevel=0.012,
            ))
        objs.append(add_beam_between(
            f"HullGrabRail_{sx}",
            (sx * 1.39, 0.12, 1.66), (sx * 1.39, 0.74, 1.66),
            0.032, mats["Mat_BrushedTitanium"], bevel=0.005,
        ))
        # Forward LED work headlights flanking the bumper
        objs.append(add_beveled_box(
            f"HeadlightHousing_{sx}", (0.22, 0.16, 0.14), (sx * 0.78, 1.86, 1.02),
            mats["Mat_GunmetalSteel"], bevel=0.018,
        ))
        objs.append(add_beveled_box(
            f"HeadlightLens_{sx}", (0.16, 0.04, 0.09), (sx * 0.78, 1.94, 1.02),
            mats["Mat_LightWarm"], bevel=0.006,
        ))
        # Front cheek hazard accent
        objs.append(add_beveled_box(
            f"CheekAccent_{sx}", (0.32, 0.42, 0.42), (sx * 1.10, 1.18, 1.24),
            mats["Mat_SafetyAmber"], bevel=0.03,
        ))
        # External brushed-titanium propellant/coolant canister on rear flank
        objs.append(add_cylinder(
            f"SideTank_{sx}", 0.21, 0.21, 1.18,
            (sx * 1.44, -0.78, 1.18), mats["Mat_BrushedTitanium"],
            segments=18, rotation=(math.radians(90.0), 0.0, 0.0), bevel_caps=0.03,
        ))
        # Tank retention straps
        for ty in (-1.12, -0.44):
            objs.append(add_cylinder(
                f"TankStrap_{sx}_{ty}", 0.228, 0.228, 0.08,
                (sx * 1.44, ty, 1.18), mats["Mat_GunmetalSteel"],
                segments=18, rotation=(math.radians(90.0), 0.0, 0.0),
            ))

    # 4. Recessed glazed cockpit canopy with structural mullions
    canopy_frame_yz = [
        (0.68, 1.20),
        (1.74, 1.16),
        (1.48, 1.78),
        (0.72, 1.98),
    ]
    objs.append(add_extruded_profile_x(
        "CanopyFrame", canopy_frame_yz, -0.84, 0.84,
        mats["Mat_GunmetalSteel"], bevel=0.035,
    ))
    canopy_glass_yz = [
        (0.76, 1.26),
        (1.78, 1.21),
        (1.52, 1.74),
        (0.78, 1.92),
    ]
    objs.append(add_extruded_profile_x(
        "CanopyGlass", canopy_glass_yz, -0.76, 0.76,
        mats["Mat_CanopyGlass"], bevel=0.025,
    ))
    # Center vertical windshield mullion + brow visor
    objs.append(add_beam_between(
        "CanopyMullionCenter", (0.0, 1.76, 1.20), (0.0, 1.50, 1.76),
        0.055, mats["Mat_GunmetalSteel"], bevel=0.008,
    ))
    objs.append(add_beveled_box(
        "CanopyVisor", (1.76, 0.34, 0.08), (0.0, 1.32, 1.92),
        mats["Mat_HullSlate"], bevel=0.02, rotation=(-0.18, 0.0, 0.0),
    ))
    # Subtle cockpit interior instrument glow strip
    objs.append(add_beveled_box(
        "CockpitDashGlow", (0.96, 0.14, 0.07), (0.0, 1.44, 1.28),
        mats["Mat_ScreenCyan"], bevel=0.01,
    ))

    # 5. Dorsal equipment deck, radiator fins, sensor mast & warm amber beacon
    objs.append(add_beveled_box(
        "DorsalSpine", (1.28, 2.05, 0.18), (0.0, -0.48, 2.12),
        mats["Mat_HullSlate"], bevel=0.035,
    ))
    # Radiator louver fins along rear dorsal deck
    for i in range(6):
        ry = -0.35 - i * 0.20
        objs.append(add_beveled_box(
            f"RadiatorFin_{i}", (1.06, 0.06, 0.12), (0.0, ry, 2.24),
            mats["Mat_BrushedTitanium"], bevel=0.008, rotation=(0.35, 0.0, 0.0),
        ))
    # Forward dorsal safety-amber cowling + beacon housing
    objs.append(add_beveled_box(
        "DorsalBeaconBase", (0.56, 0.44, 0.12), (0.0, 0.28, 2.22),
        mats["Mat_SafetyAmber"], bevel=0.025,
    ))
    objs.append(add_cylinder(
        "BeaconHousing", 0.11, 0.09, 0.13,
        (0.0, 0.28, 2.33), mats["Mat_BeaconAmber"],
        segments=16, bevel_caps=0.015,
    ))
    objs.append(add_cylinder(
        "BeaconCap", 0.095, 0.07, 0.035,
        (0.0, 0.28, 2.40), mats["Mat_GunmetalSteel"],
        segments=16,
    ))
    # Asymmetric comms/lidar mast on port dorsal shoulder
    objs.append(add_cylinder(
        "LidarMast", 0.04, 0.03, 0.34,
        (-0.56, 0.12, 2.30), mats["Mat_BrushedTitanium"], segments=12,
    ))
    objs.append(add_beveled_box(
        "LidarHead", (0.16, 0.20, 0.12), (-0.56, 0.14, 2.48),
        mats["Mat_GunmetalSteel"], bevel=0.018,
    ))

    # 6. Twin articulated robotic manipulator arms (front-lower shoulder mounts)
    arm_configs = [
        # (side_sign, elbow_pos, wrist_pos, claw_open)
        (-1.0, (-1.18, 2.28, 1.04), (-0.92, 2.78, 0.84)),
        (1.0, (1.22, 2.18, 1.12), (0.98, 2.68, 0.96)),
    ]
    for sx, elbow, wrist in arm_configs:
        shoulder = (sx * 0.98, 1.66, 0.96)
        # Shoulder turret
        objs.append(add_cylinder(
            f"ArmShoulder_{sx}", 0.16, 0.16, 0.22,
            shoulder, mats["Mat_SafetyAmber"], segments=16,
            rotation=(0.0, math.radians(90.0), 0.0), bevel_caps=0.02,
        ))
        # Upper arm boom + hydraulic piston
        objs.append(add_beam_between(
            f"ArmUpper_{sx}", shoulder, elbow, 0.11, mats["Mat_GunmetalSteel"], bevel=0.015,
        ))
        objs.append(add_beam_between(
            f"ArmPiston_{sx}",
            (shoulder[0], shoulder[1] + 0.04, shoulder[2] + 0.12),
            (elbow[0], elbow[1] - 0.08, elbow[2] + 0.08),
            0.045, mats["Mat_ChromePiston"], bevel=0.005,
        ))
        # Elbow drum
        objs.append(add_cylinder(
            f"ArmElbow_{sx}", 0.11, 0.11, 0.18,
            elbow, mats["Mat_SafetyAmber"], segments=14,
            rotation=(0.0, math.radians(90.0), 0.0), bevel_caps=0.015,
        ))
        # Forearm boom
        objs.append(add_beam_between(
            f"ArmForearm_{sx}", elbow, wrist, 0.085, mats["Mat_BrushedTitanium"], bevel=0.012,
        ))
        # Wrist cuff + twin gripper claws
        objs.append(add_cylinder(
            f"ArmWrist_{sx}", 0.08, 0.075, 0.12,
            wrist, mats["Mat_GunmetalSteel"], segments=12,
            rotation=(math.radians(90.0), 0.0, 0.0),
        ))
        for jaw in (-1.0, 1.0):
            p_jaw_mid = (wrist[0] + jaw * 0.09, wrist[1] + 0.14, wrist[2])
            p_jaw_tip = (wrist[0] + jaw * 0.04, wrist[1] + 0.28, wrist[2])
            objs.append(add_beam_between(
                f"ClawBase_{sx}_{jaw}", wrist, p_jaw_mid, 0.036, mats["Mat_SafetyAmber"], bevel=0.005,
            ))
            objs.append(add_beam_between(
                f"ClawTip_{sx}_{jaw}", p_jaw_mid, p_jaw_tip, 0.028, mats["Mat_GunmetalSteel"], bevel=0.004,
            ))

    # 7. Twin rear main gimbaled thruster bells + engine bulkhead
    objs.append(add_beveled_box(
        "EngineBulkhead", (1.92, 0.34, 1.02), (0.0, -1.96, 1.32),
        mats["Mat_GunmetalSteel"], bevel=0.04,
    ))
    for sx in (-0.54, 0.54):
        # Outer thruster bell
        objs.append(add_cylinder(
            f"ThrusterBell_{sx}", 0.42, 0.24, 0.62,
            (sx, -2.32, 1.24), mats["Mat_ThrusterAlloy"],
            segments=22, rotation=(math.radians(90.0), 0.0, 0.0), bevel_caps=0.02,
        ))
        # Gimbal collar ring
        objs.append(add_cylinder(
            f"ThrusterCollar_{sx}", 0.29, 0.29, 0.14,
            (sx, -2.04, 1.24), mats["Mat_BrushedTitanium"],
            segments=20, rotation=(math.radians(90.0), 0.0, 0.0),
        ))
    # 4 corner RCS thruster quad pods
    for sx in (-1.22, 1.22):
        for sy in (-1.45, 0.92):
            objs.append(add_beveled_box(
                f"RCSPod_{sx}_{sy}", (0.20, 0.26, 0.18), (sx, sy, 1.84),
                mats["Mat_GunmetalSteel"], bevel=0.02,
            ))

    return objs


# ---------------------------------------------------------------------------
# 2. MODULAR STRUCTURAL FAMILY
# ---------------------------------------------------------------------------
def build_struct_hangar_bay(mats: Dict[str, bpy.types.Material]) -> List[bpy.types.Object]:
    """25.0 x 15.0 x 8.5 m orbital maintenance hangar bay with ribbed arches,
    recessed wall cladding, warm overhead luminaire housings, and a large dramatic
    open space-bay portal at Y = +7.5 (maps to Z = -7.5 in Godot)."""
    objs: List[bpy.types.Object] = []
    half_x = 12.5
    half_y = 7.5
    height = 8.5

    # Side walls (X = -12.5 and X = +12.5) with recessed panels & lower dado
    for sx in (-1.0, 1.0):
        wx = sx * half_x
        # Lower armored dado
        objs.append(add_beveled_box(
            f"SideDado_{sx}", (0.45, 15.0, 2.2), (wx, 0.0, 1.1),
            mats["Mat_WallPanelDark"], bevel=0.04,
        ))
        # Mid horizontal safety-amber stripe along hangar wall
        objs.append(add_beveled_box(
            f"SideWallStripe_{sx}", (0.50, 14.4, 0.18), (wx - sx * 0.03, 0.0, 2.25),
            mats["Mat_SafetyAmber"], bevel=0.015,
        ))
        # Upper acoustic/thermal cladding wall
        objs.append(add_beveled_box(
            f"SideUpperWall_{sx}", (0.42, 15.0, 6.1), (wx, 0.0, 5.45),
            mats["Mat_WallPanelLight"], bevel=0.04,
        ))
        # Crane rail corbel running full length of hangar
        objs.append(add_beveled_box(
            f"CraneRailBeam_{sx}", (0.72, 14.8, 0.42), (wx - sx * 0.42, 0.0, 6.22),
            mats["Mat_GunmetalSteel"], bevel=0.03,
        ))

    # Rear bulkhead wall (Y = -7.5 -> Godot Z = +7.5) with recessed service bay door
    objs.append(add_beveled_box(
        "RearBulkhead", (25.4, 0.55, height), (0.0, -half_y, height * 0.5),
        mats["Mat_WallPanelDark"], bevel=0.05,
    ))
    objs.append(add_beveled_box(
        "RearUpperCladding", (23.6, 0.25, 4.4), (0.0, -half_y + 0.34, 5.8),
        mats["Mat_WallPanelLight"], bevel=0.04,
    ))
    # Rear airlock service blast door frame
    objs.append(add_beveled_box(
        "RearAirlockFrame", (5.4, 0.48, 3.8), (0.0, -half_y + 0.38, 1.9),
        mats["Mat_GunmetalSteel"], bevel=0.05,
    ))
    objs.append(add_beveled_box(
        "RearAirlockDoor", (4.5, 0.32, 3.3), (0.0, -half_y + 0.42, 1.65),
        mats["Mat_HullSlate"], bevel=0.04,
    ))
    objs.append(add_beveled_box(
        "RearAirlockStripe", (4.6, 0.36, 0.16), (0.0, -half_y + 0.44, 3.45),
        mats["Mat_SafetyAmber"], bevel=0.015,
    ))

    # Roof ceiling deck with recessed structural coffers
    objs.append(add_beveled_box(
        "CeilingShell", (25.6, 15.4, 0.48), (0.0, 0.0, height + 0.20),
        mats["Mat_WallPanelDark"], bevel=0.05,
    ))

    # 5 Ribbed structural portal arches spanning X = -12.5 to +12.5
    arch_ys = [-7.0, -3.5, 0.0, 3.5, 7.0]
    for idx, ay in enumerate(arch_ys):
        # Vertical columns + knee haunches + ceiling girder
        for sx in (-1.0, 1.0):
            objs.append(add_beveled_box(
                f"ArchCol_{idx}_{sx}", (0.68, 0.56, 8.3), (sx * (half_x - 0.38), ay, 4.15),
                mats["Mat_GunmetalSteel"], bevel=0.04,
            ))
            # Chamfered knee brace at top corners
            objs.append(add_beam_between(
                f"ArchHaunch_{idx}_{sx}",
                (sx * (half_x - 0.55), ay, 6.45),
                (sx * (half_x - 2.35), ay, 8.15),
                0.42, mats["Mat_GunmetalSteel"], bevel=0.03,
            ))
        # Overhead arch roof girder
        objs.append(add_beveled_box(
            f"ArchRoofBeam_{idx}", (24.6, 0.52, 0.62), (0.0, ay, height - 0.30),
            mats["Mat_GunmetalSteel"], bevel=0.04,
        ))

    # Overhead linear warm tungsten work-light luminaires between arches
    for row_y in (-5.25, -1.75, 1.75, 5.25):
        for lx in (-6.5, 0.0, 6.5):
            objs.append(add_beveled_box(
                f"LuminaireHousing_{row_y}_{lx}", (3.4, 0.44, 0.16), (lx, row_y, height - 0.14),
                mats["Mat_GunmetalSteel"], bevel=0.02,
            ))
            objs.append(add_beveled_box(
                f"LuminaireEmitter_{row_y}_{lx}", (3.1, 0.28, 0.06), (lx, row_y, height - 0.22),
                mats["Mat_LightWarm"], bevel=0.01,
            ))

    # Dramatic OPEN HANGAR BAY PORTAL at Y = +7.5 (Godot Z = -7.5)
    # Massive chamfered blast-door portal frame leaving a 19.6 m wide x 6.5 m tall open space vista!
    for sx in (-1.0, 1.0):
        # Left & right portal jamb piers
        objs.append(add_beveled_box(
            f"PortalPier_{sx}", (2.6, 0.92, height), (sx * (half_x - 1.3), half_y, height * 0.5),
            mats["Mat_HullSlate"], bevel=0.06,
        ))
        # Inner chamfered safety-amber portal trim
        objs.append(add_beveled_box(
            f"PortalTrim_{sx}", (0.28, 0.98, 6.5), (sx * 9.85, half_y, 3.25),
            mats["Mat_SafetyAmber"], bevel=0.025,
        ))
        # Partially retracted blast-door leaf edges for silhouette depth
        objs.append(add_beveled_box(
            f"PortalBlastEdge_{sx}", (0.65, 0.34, 6.4), (sx * 9.55, half_y + 0.10, 3.2),
            mats["Mat_GunmetalSteel"], bevel=0.03,
        ))
    # Massive upper portal lintel header (Z = 6.5 to 8.5)
    objs.append(add_beveled_box(
        "PortalHeader", (25.4, 1.05, 2.0), (0.0, half_y, 7.5),
        mats["Mat_HullSlate"], bevel=0.06,
    ))
    objs.append(add_beveled_box(
        "PortalHeaderStripe", (19.9, 1.10, 0.24), (0.0, half_y, 6.56),
        mats["Mat_SafetyAmber"], bevel=0.02,
    ))
    # Threshold coaming strip at base of open portal
    objs.append(add_beveled_box(
        "PortalThreshold", (20.2, 0.65, 0.08), (0.0, half_y + 0.18, 0.04),
        mats["Mat_GunmetalSteel"], bevel=0.015,
    ))

    return objs


def build_struct_gantry_truss(mats: Dict[str, bpy.types.Material]) -> List[bpy.types.Object]:
    """23.2 x 1.8 x 1.35 m overhead bridge gantry crane truss with Warren bracing & hoist trolley."""
    objs: List[bpy.types.Object] = []
    span = 23.0
    half_span = span * 0.5
    truss_h = 0.95
    beam_y = 0.62

    # Twin longitudinal top & bottom chords
    for sy in (-beam_y, beam_y):
        objs.append(add_beveled_box(
            f"ChordBottom_{sy}", (span, 0.18, 0.18), (0.0, sy, 0.18),
            mats["Mat_GunmetalSteel"], bevel=0.02,
        ))
        objs.append(add_beveled_box(
            f"ChordTop_{sy}", (span, 0.18, 0.18), (0.0, sy, 0.18 + truss_h),
            mats["Mat_SafetyAmber"], bevel=0.02,
        ))

    # Diagonal Warren truss bracing along both sides + cross ties
    num_bays = 12
    bay_w = span / num_bays
    for i in range(num_bays + 1):
        x = -half_span + i * bay_w
        # Cross ties connecting front & rear chords
        objs.append(add_beveled_box(
            f"CrossTieBot_{i}", (0.12, beam_y * 2.0 + 0.14, 0.12), (x, 0.0, 0.18),
            mats["Mat_GunmetalSteel"], bevel=0.015,
        ))
        objs.append(add_beveled_box(
            f"CrossTieTop_{i}", (0.12, beam_y * 2.0 + 0.14, 0.12), (x, 0.0, 0.18 + truss_h),
            mats["Mat_GunmetalSteel"], bevel=0.015,
        ))
        if i < num_bays:
            x_next = x + bay_w
            for sy in (-beam_y, beam_y):
                if i % 2 == 0:
                    p0, p1 = (x, sy, 0.18), (x_next, sy, 0.18 + truss_h)
                else:
                    p0, p1 = (x, sy, 0.18 + truss_h), (x_next, sy, 0.18)
                objs.append(add_beam_between(
                    f"Diag_{i}_{sy}", p0, p1, 0.09, mats["Mat_GunmetalSteel"], bevel=0.01,
                ))

    # End carriage bogies
    for sx in (-1.0, 1.0):
        objs.append(add_beveled_box(
            f"EndCarriage_{sx}", (0.48, 2.05, 0.56), (sx * (half_span + 0.14), 0.0, 0.34),
            mats["Mat_SafetyAmber"], bevel=0.03,
        ))

    # Central hoist trolley & hook block (offset slightly for visual interest)
    tx = 2.6
    objs.append(add_beveled_box(
        "HoistTrolley", (1.65, 1.48, 0.44), (tx, 0.0, 0.48),
        mats["Mat_SafetyAmber"], bevel=0.035,
    ))
    objs.append(add_cylinder(
        "HoistDrum", 0.24, 0.24, 0.86,
        (tx, 0.0, 0.52), mats["Mat_BrushedTitanium"],
        segments=16, rotation=(math.radians(90.0), 0.0, 0.0),
    ))
    objs.append(add_beveled_box(
        "HookBlock", (0.42, 0.34, 0.36), (tx, 0.0, 0.05),
        mats["Mat_GunmetalSteel"], bevel=0.03,
    ))

    return objs


def build_struct_deck_plate(mats: Dict[str, bpy.types.Material]) -> List[bpy.types.Object]:
    """5.0 x 5.0 x 0.12 m modular orbital hangar deck plate with beveled seams,
    tie-down anchor pockets, and crisp safety lane markings."""
    objs: List[bpy.types.Object] = []

    # Primary deck slab (base at Z = 0.0, top at Z = 0.12)
    objs.append(add_beveled_box(
        "DeckSlab", (4.96, 4.96, 0.115), (0.0, 0.0, 0.0575),
        mats["Mat_DeckConcrete"], bevel=0.018,
    ))
    # Subtle structural steel perimeter trim frame
    for sx in (-2.42, 2.42):
        objs.append(add_beveled_box(
            f"DeckTrimX_{sx}", (0.10, 4.94, 0.118), (sx, 0.0, 0.059),
            mats["Mat_GunmetalSteel"], bevel=0.008,
        ))
    for sy in (-2.42, 2.42):
        objs.append(add_beveled_box(
            f"DeckTrimY_{sy}", (4.94, 0.10, 0.118), (0.0, sy, 0.059),
            mats["Mat_GunmetalSteel"], bevel=0.008,
        ))
    # Crisp painted safety-bay corner markings (flush on top surface)
    for sx in (-1.95, 1.95):
        objs.append(add_beveled_box(
            f"LaneStripe_{sx}", (0.14, 3.80, 0.008), (sx, 0.0, 0.117),
            mats["Mat_DeckLaneYellow"], bevel=0.002,
        ))
    # 4 deck tie-down anchor plates
    for sx in (-1.25, 1.25):
        for sy in (-1.25, 1.25):
            objs.append(add_beveled_box(
                f"TieDown_{sx}_{sy}", (0.34, 0.34, 0.012), (sx, sy, 0.116),
                mats["Mat_BrushedTitanium"], bevel=0.004,
            ))

    return objs


# ---------------------------------------------------------------------------
# 3. MODULAR EQUIPMENT FAMILY
# ---------------------------------------------------------------------------
def build_equip_tool_rack(mats: Dict[str, bpy.types.Material]) -> List[bpy.types.Object]:
    """2.2 x 0.8 x 1.85 m industrial hangar tool rack & rolling cabinet."""
    objs: List[bpy.types.Object] = []

    # 4 heavy rubber caster feet (grounded at Z = 0.0)
    for sx in (-0.95, 0.95):
        for sy in (-0.30, 0.30):
            objs.append(add_cylinder(
                f"Caster_{sx}_{sy}", 0.075, 0.075, 0.08,
                (sx, sy, 0.075), mats["Mat_RubberTrim"],
                segments=14, rotation=(math.radians(90.0), 0.0, 0.0),
            ))
    # Base plinth
    objs.append(add_beveled_box(
        "RackBase", (2.16, 0.78, 0.12), (0.0, 0.0, 0.18),
        mats["Mat_GunmetalSteel"], bevel=0.02,
    ))
    # Lower safety-amber drawer chest
    objs.append(add_beveled_box(
        "DrawerCabinet", (1.96, 0.68, 0.68), (0.0, 0.0, 0.58),
        mats["Mat_SafetyAmber"], bevel=0.025,
    ))
    # 3 brushed titanium drawer pulls
    for dz in (0.38, 0.58, 0.78):
        objs.append(add_beveled_box(
            f"DrawerPull_{dz}", (1.58, 0.06, 0.045), (0.0, 0.36, dz),
            mats["Mat_BrushedTitanium"], bevel=0.008,
        ))
    # Worktop slab
    objs.append(add_beveled_box(
        "Worktop", (2.18, 0.78, 0.06), (0.0, 0.0, 0.95),
        mats["Mat_HullSlate"], bevel=0.015,
    ))
    # Rear upright frame posts & pegboard backplate
    for sx in (-1.02, 1.02):
        objs.append(add_beveled_box(
            f"Upright_{sx}", (0.08, 0.08, 0.90), (sx, -0.32, 1.40),
            mats["Mat_GunmetalSteel"], bevel=0.012,
        ))
    objs.append(add_beveled_box(
        "Pegboard", (2.00, 0.04, 0.78), (0.0, -0.32, 1.38),
        mats["Mat_WallPanelDark"], bevel=0.008,
    ))
    # Hanging industrial wrenches & calibration bars on pegboard
    for idx, tx in enumerate((-0.72, -0.46, -0.20, 0.12, 0.42, 0.70)):
        h = 0.28 + (idx % 3) * 0.09
        objs.append(add_beveled_box(
            f"ToolBar_{idx}", (0.045, 0.035, h), (tx, -0.28, 1.44 - h * 0.15),
            mats["Mat_BrushedTitanium"], bevel=0.006,
        ))
    # Top canopy shelf & mounted diagnostic cases
    objs.append(add_beveled_box(
        "TopShelf", (2.12, 0.42, 0.05), (0.0, -0.15, 1.82),
        mats["Mat_GunmetalSteel"], bevel=0.01,
    ))
    objs.append(add_beveled_box(
        "DiagCaseA", (0.48, 0.30, 0.24), (-0.56, -0.04, 1.10),
        mats["Mat_CeramicWhite"], bevel=0.02,
    ))
    objs.append(add_beveled_box(
        "DiagCaseB", (0.42, 0.28, 0.20), (0.62, -0.02, 1.08),
        mats["Mat_HullSlate"], bevel=0.02,
    ))

    return objs


def build_equip_coolant_pod(mats: Dict[str, bpy.types.Material]) -> List[bpy.types.Object]:
    """1.65 x 1.25 x 1.55 m pressurized orbital coolant/propellant transfer pod."""
    objs: List[bpy.types.Object] = []

    # Heavy skid base (grounded at Z = 0.0)
    for sy in (-0.48, 0.48):
        objs.append(add_beveled_box(
            f"PodSkid_{sy}", (1.62, 0.16, 0.14), (0.0, sy, 0.07),
            mats["Mat_GunmetalSteel"], bevel=0.02,
        ))
    objs.append(add_beveled_box(
        "PodDeck", (1.56, 1.14, 0.10), (0.0, 0.0, 0.18),
        mats["Mat_HullSlate"], bevel=0.02,
    ))

    # Twin horizontal brushed-titanium pressure tanks
    for sy in (-0.30, 0.30):
        objs.append(add_cylinder(
            f"CoolantTank_{sy}", 0.26, 0.26, 1.24,
            (-0.06, sy, 0.68), mats["Mat_BrushedTitanium"],
            segments=20, rotation=(0.0, math.radians(90.0), 0.0), bevel_caps=0.05,
        ))
        # Ceramic end-cap band
        objs.append(add_cylinder(
            f"TankBand_{sy}", 0.275, 0.275, 0.18,
            (-0.06, sy, 0.68), mats["Mat_CeramicWhite"],
            segments=20, rotation=(0.0, math.radians(90.0), 0.0),
        ))
        # Saddle cradles
        for sx in (-0.44, 0.32):
            objs.append(add_beveled_box(
                f"Saddle_{sy}_{sx}", (0.14, 0.48, 0.28), (sx, sy, 0.36),
                mats["Mat_GunmetalSteel"], bevel=0.015,
            ))

    # Forward manifold & gauge control box
    objs.append(add_beveled_box(
        "ManifoldBox", (0.28, 0.74, 0.66), (0.64, 0.0, 0.66),
        mats["Mat_HullSlate"], bevel=0.025,
    ))
    objs.append(add_beveled_box(
        "ManifoldDisplay", (0.04, 0.34, 0.18), (0.78, 0.0, 0.80),
        mats["Mat_ScreenCyan"], bevel=0.005,
    ))

    # Protective safety-amber roll cage
    for sx in (-0.74, 0.74):
        for sy in (-0.54, 0.54):
            objs.append(add_beam_between(
                f"CagePost_{sx}_{sy}", (sx, sy, 0.22), (sx, sy, 1.48),
                0.065, mats["Mat_SafetyAmber"], bevel=0.01,
            ))
    for sy in (-0.54, 0.54):
        objs.append(add_beam_between(
            f"CageRailX_{sy}", (-0.74, sy, 1.48), (0.74, sy, 1.48),
            0.065, mats["Mat_SafetyAmber"], bevel=0.01,
        ))
    for sx in (-0.74, 0.74):
        objs.append(add_beam_between(
            f"CageRailY_{sx}", (sx, -0.54, 1.48), (sx, 0.54, 1.48),
            0.065, mats["Mat_SafetyAmber"], bevel=0.01,
        ))

    return objs


def build_equip_console_station(mats: Dict[str, bpy.types.Material]) -> List[bpy.types.Object]:
    """1.80 x 0.95 x 1.65 m orbital hangar telemetry & bay-control console station."""
    objs: List[bpy.types.Object] = []

    # Heavy pedestal base (grounded at Z = 0.0)
    objs.append(add_beveled_box(
        "ConsoleBase", (1.74, 0.88, 0.12), (0.0, 0.0, 0.06),
        mats["Mat_GunmetalSteel"], bevel=0.02,
    ))
    # Main angled body pedestal
    objs.append(add_beveled_box(
        "ConsolePedestal", (1.58, 0.64, 0.78), (0.0, -0.06, 0.50),
        mats["Mat_HullSlate"], bevel=0.03,
    ))
    # Ceramic side armor cheeks
    for sx in (-0.84, 0.84):
        objs.append(add_beveled_box(
            f"ConsoleCheek_{sx}", (0.10, 0.78, 0.96), (sx, -0.02, 0.58),
            mats["Mat_CeramicWhite"], bevel=0.02,
        ))
    # Sloped operator keyboard/control deck
    objs.append(add_beveled_box(
        "ControlDeck", (1.66, 0.48, 0.10), (0.0, 0.16, 0.92),
        mats["Mat_GunmetalSteel"], bevel=0.02, rotation=(0.24, 0.0, 0.0),
    ))
    # Upper dual-screen telemetry hood
    objs.append(add_beveled_box(
        "MonitorHood", (1.68, 0.34, 0.62), (0.0, -0.14, 1.32),
        mats["Mat_HullSlate"], bevel=0.03, rotation=(-0.18, 0.0, 0.0),
    ))
    # Twin diagnostic screens
    for sx in (-0.42, 0.42):
        objs.append(add_beveled_box(
            f"Screen_{sx}", (0.70, 0.04, 0.42), (sx, 0.02, 1.32),
            mats["Mat_ScreenCyan"], bevel=0.008, rotation=(-0.18, 0.0, 0.0),
        ))
    # Top safety-amber status trim bar
    objs.append(add_beveled_box(
        "ConsoleTopTrim", (1.58, 0.16, 0.06), (0.0, -0.16, 1.62),
        mats["Mat_SafetyAmber"], bevel=0.012,
    ))

    return objs


def build_equip_safety_bollard(mats: Dict[str, bpy.types.Material]) -> List[bpy.types.Object]:
    """0.46 x 0.46 x 1.05 m chamfered octagonal deck safety bollard."""
    objs: List[bpy.types.Object] = []

    # Bolted steel baseplate (grounded at Z = 0.0)
    objs.append(add_cylinder(
        "BollardBase", 0.23, 0.21, 0.07,
        (0.0, 0.0, 0.035), mats["Mat_GunmetalSteel"],
        segments=8, bevel_caps=0.01, smooth=False,
    ))
    # Main safety-amber octagonal post
    objs.append(add_cylinder(
        "BollardPost", 0.135, 0.115, 0.88,
        (0.0, 0.0, 0.50), mats["Mat_SafetyAmber"],
        segments=8, bevel_caps=0.015, smooth=False,
    ))
    # Dark rubber impact collar band
    objs.append(add_cylinder(
        "BollardBand", 0.142, 0.138, 0.18,
        (0.0, 0.0, 0.64), mats["Mat_RubberTrim"],
        segments=8, smooth=False,
    ))
    # Top warm amber beacon cap
    objs.append(add_cylinder(
        "BollardCap", 0.105, 0.085, 0.09,
        (0.0, 0.0, 0.985), mats["Mat_BeaconAmber"],
        segments=12, bevel_caps=0.012, smooth=True,
    ))

    return objs


# ---------------------------------------------------------------------------
# Main Authoring Pipeline
# ---------------------------------------------------------------------------
ASSET_REGISTRY = [
    ("hero_maintenance_tug", "hero", build_hero_maintenance_tug, 0.50, 0.22),
    ("struct_hangar_bay", "structural", build_struct_hangar_bay, 0.52, 0.26),
    ("struct_gantry_truss", "structural", build_struct_gantry_truss, 0.50, 0.24),
    ("struct_deck_plate", "structural", build_struct_deck_plate, 0.55, 0.28),
    ("equip_tool_rack", "equipment", build_equip_tool_rack, 0.50, 0.25),
    ("equip_coolant_pod", "equipment", build_equip_coolant_pod, 0.50, 0.24),
    ("equip_console_station", "equipment", build_equip_console_station, 0.50, 0.25),
    ("equip_safety_bollard", "equipment", build_equip_safety_bollard, 0.55, 0.30),
]


def main() -> None:
    manifest_assets = []
    total_blend_bytes = 0
    total_glb_bytes = 0

    for asset_id, category, builder_fn, lod1_ratio, lod2_ratio in ASSET_REGISTRY:
        reset_scene()
        mats = build_materials()
        parts = builder_fn(mats)
        normalize_and_ground_objects(parts)
        joined = join_objects(asset_id, parts)
        info = export_lod_set(asset_id, joined, lod1_ratio, lod2_ratio)
        info["category"] = category
        manifest_assets.append(info)

        total_blend_bytes += int(info["blend_size_bytes"])
        for lod_data in info["lods"].values():
            total_glb_bytes += int(lod_data["size_bytes"])

        print(
            f"[OK] {asset_id:24s} | "
            f"extents={info['extents_m']['width_x']}x{info['extents_m']['height_y']}x{info['extents_m']['depth_z']}m | "
            f"LOD0={info['lods']['LOD0']['triangles']:5d} "
            f"LOD1={info['lods']['LOD1']['triangles']:5d} "
            f"LOD2={info['lods']['LOD2']['triangles']:5d} tris"
        )

    total_bytes = total_blend_bytes + total_glb_bytes
    manifest = {
        "pilot": "orbital-maintenance-hangar",
        "schema_version": "1.0.0",
        "authoring_tool": f"Blender {bpy.app.version_string}",
        "target_engine": "Godot 4.7.2 Forward+ Vulkan",
        "coordinate_convention": "1 unit = 1 m, +Y up (glTF 2.0), grounded min.Y = 0.0",
        "pbr_policy": "All dielectric materials strictly enforce metallic == 0.0; metallic == 0.85 reserved exclusively for bare brushed metals.",
        "license": "MIT",
        "totals": {
            "asset_count": len(manifest_assets),
            "blend_bytes": total_blend_bytes,
            "glb_bytes": total_glb_bytes,
            "combined_bytes": total_bytes,
            "combined_mb": round(total_bytes / (1024.0 * 1024.0), 3),
        },
        "assets": manifest_assets,
    }

    MANIFEST_PATH.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(
        f"[DONE] Wrote {MANIFEST_PATH.name} | "
        f"Total .blend={total_blend_bytes/1024:.1f} KB, "
        f".glb={total_glb_bytes/1024:.1f} KB, "
        f"combined={total_bytes/(1024*1024):.2f} MB"
    )


if __name__ == "__main__":
    main()
