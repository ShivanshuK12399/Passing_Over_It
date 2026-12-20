"""
Procedural Blender 5.2 generator for the Passing Over It
"Floating Sky Stadium" (38m octagonal bowl, Toy-Block / Stumble-Style).

Usage:
    blender --background --python Tools/Blender/build_stadium_arena.py

Exports 8 modular Unity-ready FBX files to Assets/Models/Arena/
and renders 3 multi-angle verification PNGs to the scratch directory.
"""

import math
import os
import sys
import bpy
import bmesh
from mathutils import Vector, Matrix

# ---------------------------------------------------------------------------
# Paths
# ---------------------------------------------------------------------------
SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
REPO_ROOT = os.path.abspath(os.path.join(SCRIPT_DIR, "..", ".."))
OUT_FBX_DIR = os.path.join(REPO_ROOT, "Assets", "Models", "Arena")
RENDER_DIR = r"C:\Users\shiva\.gemini\antigravity\brain\781c4872-c662-4644-903c-2297b1c4fefd\scratch"
os.makedirs(OUT_FBX_DIR, exist_ok=True)
os.makedirs(RENDER_DIR, exist_ok=True)

# ---------------------------------------------------------------------------
# Shared Palette (matches approved Floating Sky Stadium concept art)
# Zero pure reds reserved exclusively for the bomb carrier.
# ---------------------------------------------------------------------------
PALETTE = {
    "Mat_Floor_Cobalt":   ("#3B7FA8", 0.85),
    "Mat_Floor_TealRing": ("#2E9E9E", 0.82),
    "Mat_Dais_Mint":      ("#5AC896", 0.78),
    "Mat_Trim_Cream":     ("#EFECE4", 0.80),
    "Mat_Wall_Navy":      ("#2B3E5C", 0.80),
    "Mat_Pillar_Violet":  ("#6E63B8", 0.76),
    "Mat_Block_Gold":     ("#F5B942", 0.74),
    "Mat_Gate_Cyan":      ("#28D2E8", 0.70),
}


def hex_to_linear_rgba(hex_str):
    h = hex_str.lstrip("#")
    srgb = [int(h[i : i + 2], 16) / 255.0 for i in (0, 2, 4)]

    def to_lin(c):
        return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4

    return (to_lin(srgb[0]), to_lin(srgb[1]), to_lin(srgb[2]), 1.0)


def get_or_create_material(name):
    if name in bpy.data.materials:
        return bpy.data.materials[name]
    hex_col, roughness = PALETTE[name]
    mat = bpy.data.materials.new(name=name)
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes.get("Principled BSDF")
    if bsdf:
        bsdf.inputs["Base Color"].default_value = hex_to_linear_rgba(hex_col)
        bsdf.inputs["Roughness"].default_value = roughness
        if "Specular IOR Level" in bsdf.inputs:
            bsdf.inputs["Specular IOR Level"].default_value = 0.25
    return mat


def reset_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.unit_settings.scale_length = 1.0
    for name in PALETTE:
        get_or_create_material(name)
    return scene


def make_mesh_object(name, bm, mat_names, collection=None):
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()

    for mname in mat_names:
        mesh.materials.append(get_or_create_material(mname))

    # Crisp stylized shading
    for poly in mesh.polygons:
        poly.use_smooth = False

    # Create clean box-projection UVs for every mesh (good for lightmaps / future trims)
    uv_layer = mesh.uv_layers.new(name="UVMap")
    for poly in mesh.polygons:
        n = poly.normal
        ax, ay, az = abs(n.x), abs(n.y), abs(n.z)
        for li in poly.loop_indices:
            v = mesh.vertices[mesh.loops[li].vertex_index].co
            if az >= ax and az >= ay:
                uv_layer.data[li].uv = (v.x * 0.25, v.y * 0.25)
            elif ax >= ay:
                uv_layer.data[li].uv = (v.y * 0.25, v.z * 0.25)
            else:
                uv_layer.data[li].uv = (v.x * 0.25, v.z * 0.25)

    obj = bpy.data.objects.new(name, mesh)
    if collection is None:
        bpy.context.scene.collection.objects.link(obj)
    else:
        collection.objects.link(obj)
    return obj


def add_box(bm, size, center=(0, 0, 0), mat_idx=0, bevel_width=0.0, bevel_segs=1, rot_z=0.0):
    mat = Matrix.Translation(center) @ Matrix.Rotation(rot_z, 4, "Z") @ Matrix.Diagonal((size[0], size[1], size[2], 1.0))
    ret = bmesh.ops.create_cube(bm, size=1.0, matrix=mat)
    verts = ret["verts"]
    faces = list({f for v in verts for f in v.link_faces})
    for f in faces:
        f.material_index = mat_idx
    if bevel_width > 0.0:
        edges = list({e for v in verts for e in v.link_edges})
        bev = bmesh.ops.bevel(
            bm,
            geom=edges,
            offset=bevel_width,
            segments=bevel_segs,
            profile=0.5,
            affect="EDGES",
            clamp_overlap=True,
        )
        for f in bev["faces"]:
            f.material_index = mat_idx
    return verts


def add_ngon_prism(bm, radius, height, sides=8, z_bottom=0.0, angle_offset_deg=22.5, mat_idx_top=0, mat_idx_side=None, mat_idx_bottom=None, top_radius=None):
    if mat_idx_side is None:
        mat_idx_side = mat_idx_top
    if mat_idx_bottom is None:
        mat_idx_bottom = mat_idx_side
    if top_radius is None:
        top_radius = radius
    off = math.radians(angle_offset_deg)
    bot_verts = []
    top_verts = []
    for i in range(sides):
        a = off + i * (2.0 * math.pi / sides)
        ca, sa = math.cos(a), math.sin(a)
        bot_verts.append(bm.verts.new((radius * ca, radius * sa, z_bottom)))
        top_verts.append(bm.verts.new((top_radius * ca, top_radius * sa, z_bottom + height)))

    f_top = bm.faces.new(top_verts)
    f_top.material_index = mat_idx_top
    f_bot = bm.faces.new(list(reversed(bot_verts)))
    f_bot.material_index = mat_idx_bottom

    for i in range(sides):
        j = (i + 1) % sides
        f_side = bm.faces.new([bot_verts[i], bot_verts[j], top_verts[j], top_verts[i]])
        f_side.material_index = mat_idx_side


def add_annulus_prism(bm, r_in, r_out, z_bottom, height, sides=8, angle_offset_deg=22.5, mat_idx=0):
    off = math.radians(angle_offset_deg)
    ib, ob, it, ot = [], [], [], []
    for i in range(sides):
        a = off + i * (2.0 * math.pi / sides)
        ca, sa = math.cos(a), math.sin(a)
        ib.append(bm.verts.new((r_in * ca, r_in * sa, z_bottom)))
        ob.append(bm.verts.new((r_out * ca, r_out * sa, z_bottom)))
        it.append(bm.verts.new((r_in * ca, r_in * sa, z_bottom + height)))
        ot.append(bm.verts.new((r_out * ca, r_out * sa, z_bottom + height)))

    for i in range(sides):
        j = (i + 1) % sides
        for quad in (
            [it[i], ot[i], ot[j], it[j]],
            [ob[i], ib[i], ib[j], ob[j]],
            [ob[i], ob[j], ot[j], ot[i]],
            [ib[j], ib[i], it[i], it[j]],
        ):
            f = bm.faces.new(quad)
            f.material_index = mat_idx


# ---------------------------------------------------------------------------
# Modular Asset Builders (all local Z_min = 0 where placed on floor)
# ---------------------------------------------------------------------------

def build_stadium_base():
    """
    69.6m outer octagonal bowl (apothem 34.8m -> playable floor apothem 33.6m, +20% horizontal),
    stepped floating underside slab, teal mid-ring inlay, cream lane stripes,
    3.8m outer wall (height unchanged), cream coping rim, 8 corner navy posts, and 8 corner flagpoles.
    """
    mats = [
        "Mat_Floor_Cobalt",   # 0
        "Mat_Floor_TealRing", # 1
        "Mat_Trim_Cream",     # 2
        "Mat_Wall_Navy",      # 3
        "Mat_Block_Gold",     # 4
    ]
    bm = bmesh.new()

    cos225 = math.cos(math.radians(22.5))
    r_floor = 33.6 / cos225     # ~36.37m vertex radius (33.6m apothem)
    r_wall_out = 34.8 / cos225  # ~37.67m vertex radius (34.8m apothem = 69.6m dia)
    r_skirt = 35.52 / cos225

    # Main floor slab (top strictly at z = 0.0)
    add_ngon_prism(bm, r_floor, 1.4, sides=8, z_bottom=-1.4, angle_offset_deg=22.5,
                   mat_idx_top=0, mat_idx_side=3, mat_idx_bottom=3)

    # Stepped floating underside bevel tiers (like aerial concept)
    add_ngon_prism(bm, r_skirt * 0.90, 2.0, sides=8, z_bottom=-3.4, angle_offset_deg=22.5,
                   mat_idx_top=3, mat_idx_side=3, mat_idx_bottom=3, top_radius=r_skirt)
    add_ngon_prism(bm, r_skirt * 0.62, 2.0, sides=8, z_bottom=-5.4, angle_offset_deg=22.5,
                   mat_idx_top=3, mat_idx_side=3, mat_idx_bottom=3, top_radius=r_skirt * 0.84)

    # Subtle raised flush floor rings (0.018m above y=0 to avoid Z-fighting)
    add_annulus_prism(bm, 14.64, 17.28, z_bottom=0.0, height=0.018, sides=56, angle_offset_deg=0.0, mat_idx=1)
    add_annulus_prism(bm, 17.28, 17.59, z_bottom=0.0, height=0.022, sides=56, angle_offset_deg=0.0, mat_idx=2)
    add_annulus_prism(bm, 14.33, 14.64, z_bottom=0.0, height=0.022, sides=56, angle_offset_deg=0.0, mat_idx=2)
    # Outer track line
    add_annulus_prism(bm, 28.08 / cos225, 28.39 / cos225, z_bottom=0.0, height=0.02, sides=8, angle_offset_deg=22.5, mat_idx=2)

    # 8 radial crisp cream lane stripes (between teal mid-ring & embedded inside 33.6m inner wall)
    for k in range(8):
        ang = math.radians(k * 45.0)
        cx = math.cos(ang) * 25.5
        cy = math.sin(ang) * 25.5
        add_box(bm, (16.6, 0.30, 0.02), center=(cx, cy, 0.01), mat_idx=2, rot_z=ang)

    # Outer octagonal wall (3.8m tall, bottom embedded to -1.4 for watertight rim)
    add_annulus_prism(bm, r_floor - 0.05, r_wall_out, z_bottom=-1.4, height=4.85, sides=8, angle_offset_deg=22.5, mat_idx=3)
    # Outer lower decorative lip
    add_annulus_prism(bm, r_wall_out - 0.05, r_skirt, z_bottom=-1.4, height=2.0, sides=8, angle_offset_deg=22.5, mat_idx=3)
    # Cream beveled wall coping (top at z = 3.80m)
    add_annulus_prism(bm, r_floor - 0.18, r_wall_out + 0.22, z_bottom=3.45, height=0.35, sides=8, angle_offset_deg=22.5, mat_idx=2)

    # 8 Chunky Corner Wall Posts + Mounted Flagpoles (matching aerial concept art!)
    for k in range(8):
        ang = math.radians(22.5 + k * 45.0)
        r_post = (r_floor + r_wall_out) * 0.5
        px, py = math.cos(ang) * r_post, math.sin(ang) * r_post
        # Corner post (z = -0.2 .. 4.45m)
        add_box(bm, (1.85, 1.85, 4.65), center=(px, py, 2.125), mat_idx=3, bevel_width=0.16, rot_z=ang)
        # Cream cap on corner post
        add_box(bm, (2.06, 2.06, 0.30), center=(px, py, 4.50), mat_idx=2, bevel_width=0.07, rot_z=ang)

        # Slender cream flagpole (z = 4.62 .. 9.02m)
        ret = bmesh.ops.create_cone(
            bm, cap_ends=True, cap_tris=False, segments=10,
            radius1=0.10, radius2=0.08, depth=4.4,
            matrix=Matrix.Translation((px, py, 6.82)),
        )
        for v in ret["verts"]:
            for f in v.link_faces:
                f.material_index = 2

        # Gold finial ball at top
        ret_b = bmesh.ops.create_icosphere(
            bm, subdivisions=2, radius=0.22,
            matrix=Matrix.Translation((px, py, 9.08)),
        )
        for v in ret_b["verts"]:
            for f in v.link_faces:
                f.material_index = 4

        # Alternating teal / sunny-gold triangular pennant pointing tangentially
        pennant_mat = 1 if k % 2 == 0 else 4
        t_ang = ang + math.radians(75.0)
        dx, dy = math.cos(t_ang), math.sin(t_ang)
        nx, ny = -dy * 0.045, dx * 0.045
        p0a = bm.verts.new((px + nx, py + ny, 8.70))
        p1a = bm.verts.new((px + nx, py + ny, 7.36))
        p2a = bm.verts.new((px + dx * 2.5 + nx * 0.2, py + dy * 2.5 + ny * 0.2, 8.05))
        p0b = bm.verts.new((px - nx, py - ny, 8.70))
        p1b = bm.verts.new((px - nx, py - ny, 7.36))
        p2b = bm.verts.new((px + dx * 2.5 - nx * 0.2, py + dy * 2.5 - ny * 0.2, 8.05))
        for verts_f in (
            [p0a, p1a, p2a],
            [p2b, p1b, p0b],
            [p0a, p2a, p2b, p0b],
            [p2a, p1a, p1b, p2b],
            [p1a, p0a, p0b, p1b],
        ):
            f = bm.faces.new(verts_f)
            f.material_index = pennant_mat

    return make_mesh_object("Stadium_Base", bm, mats)


def build_center_dais():
    """Octagonal 19.2m dia (9.6m apothem, +20% horizontal) raised Center Hub dais, strictly +1.5m tall."""
    mats = ["Mat_Dais_Mint", "Mat_Trim_Cream", "Mat_Wall_Navy", "Mat_Block_Gold"]
    bm = bmesh.new()
    cos225 = math.cos(math.radians(22.5))
    r_dais = 9.6 / cos225

    # Navy base skirt
    add_ngon_prism(bm, r_dais + 0.16, 0.35, sides=8, z_bottom=0.0, angle_offset_deg=22.5, mat_idx_top=2, mat_idx_side=2)
    # Main body (0.35 .. 1.25m)
    add_ngon_prism(bm, r_dais, 0.90, sides=8, z_bottom=0.35, angle_offset_deg=22.5, mat_idx_top=1, mat_idx_side=2)
    # Crisp cream beveled upper collar (1.25 .. 1.50m)
    add_ngon_prism(bm, r_dais + 0.18, 0.25, sides=8, z_bottom=1.25, angle_offset_deg=22.5,
                   mat_idx_top=1, mat_idx_side=1, top_radius=r_dais + 0.06)
    # Flush mint playable deck (top at z = 1.50m)
    add_ngon_prism(bm, r_dais - 0.62, 0.04, sides=8, z_bottom=1.47, angle_offset_deg=22.5, mat_idx_top=0, mat_idx_side=1)
    # Subtle center gold medallion ring (future power-up spawn marker)
    add_annulus_prism(bm, 1.98, 2.50, z_bottom=1.50, height=0.025, sides=28, angle_offset_deg=0.0, mat_idx=3)
    return make_mesh_object("Center_Dais", bm, mats)


def build_hub_ramp():
    """
    Chunky sunny-gold ramp sloping from z=0 at y=-1.7m up to z=1.5m at y=+1.7m.
    Width along X = 4.0m (inner gold tread 3.4m + cream side curbs 0.3m each).
    """
    mats = ["Mat_Block_Gold", "Mat_Trim_Cream", "Mat_Wall_Navy"]
    bm = bmesh.new()

    def add_wedge(x0, x1, y0, y1, z0, z1, mat_idx):
        v0 = bm.verts.new((x0, y0, z0))
        v1 = bm.verts.new((x1, y0, z0))
        v2 = bm.verts.new((x1, y1, z0))
        v3 = bm.verts.new((x0, y1, z0))
        v4 = bm.verts.new((x1, y1, z1))
        v5 = bm.verts.new((x0, y1, z1))
        for fverts in (
            [v0, v1, v4, v5],  # slope
            [v0, v3, v2, v1],  # bottom
            [v3, v5, v4, v2],  # high back
            [v0, v5, v3],      # left side
            [v1, v2, v4],      # right side
        ):
            f = bm.faces.new(fverts)
            f.material_index = mat_idx

    # Main sloped tread (3.4m wide)
    add_wedge(-1.7, 1.7, -1.7, 1.7, 0.0, 1.50, mat_idx=0)
    # Slightly raised crisp cream side curbs (0.3m wide each, 0.14m lip above slope)
    for sx in (-1.85, 1.85):
        v0 = bm.verts.new((sx - 0.15, -1.7, 0.0))
        v1 = bm.verts.new((sx + 0.15, -1.7, 0.0))
        v2 = bm.verts.new((sx + 0.15, 1.7, 0.0))
        v3 = bm.verts.new((sx - 0.15, 1.7, 0.0))
        v4 = bm.verts.new((sx + 0.15, 1.7, 1.60))
        v5 = bm.verts.new((sx - 0.15, 1.7, 1.60))
        v6 = bm.verts.new((sx + 0.15, -1.7, 0.12))
        v7 = bm.verts.new((sx - 0.15, -1.7, 0.12))
        for fverts in (
            [v7, v6, v4, v5],
            [v0, v3, v2, v1],
            [v3, v5, v4, v2],
            [v0, v1, v6, v7],
            [v0, v7, v5, v3],
            [v1, v2, v4, v6],
        ):
            f = bm.faces.new(fverts)
            f.material_index = 1

    return make_mesh_object("Hub_Ramp", bm, mats)


def build_los_pillar():
    """1.8 x 1.8m beveled pillar, 3.2m tall (blocks +1m Linecast & jumps)."""
    mats = ["Mat_Wall_Navy", "Mat_Pillar_Violet", "Mat_Trim_Cream", "Mat_Block_Gold"]
    bm = bmesh.new()
    add_box(bm, (1.84, 1.84, 0.42), center=(0, 0, 0.21), mat_idx=0, bevel_width=0.08)
    add_box(bm, (1.56, 1.56, 0.16), center=(0, 0, 0.50), mat_idx=2, bevel_width=0.04)
    add_box(bm, (1.52, 1.52, 2.08), center=(0, 0, 1.62), mat_idx=1, bevel_width=0.14)
    add_box(bm, (1.60, 1.60, 0.14), center=(0, 0, 2.73), mat_idx=3, bevel_width=0.04)
    add_box(bm, (1.84, 1.84, 0.40), center=(0, 0, 3.00), mat_idx=2, bevel_width=0.09)
    return make_mesh_object("LoS_Pillar", bm, mats)


def build_dive_gate():
    """
    4.2m wide dive-under arch gate.
    Bottom of cyan horizontal crossbeam is strictly at Z = 1.40m
    (1.0m dive slides cleanly underneath; 2.0m standing player is blocked).
    """
    mats = ["Mat_Gate_Cyan", "Mat_Trim_Cream", "Mat_Wall_Navy"]
    bm = bmesh.new()

    for sx in (-1.85, 1.85):
        # Navy foot base (0.0 .. 0.24m)
        add_box(bm, (0.62, 0.72, 0.24), center=(sx, 0, 0.12), mat_idx=2, bevel_width=0.04)
        # Cream ankle collar (0.24 .. 0.42m)
        add_box(bm, (0.56, 0.64, 0.18), center=(sx, 0, 0.33), mat_idx=1, bevel_width=0.03)
        # Cyan vertical leg (0.42 .. 1.40m)
        add_box(bm, (0.50, 0.56, 0.98), center=(sx, 0, 0.91), mat_idx=0, bevel_width=0.06)
        # Cream top corner block (1.40 .. 2.04m)
        add_box(bm, (0.64, 0.72, 0.64), center=(sx, 0, 1.72), mat_idx=1, bevel_width=0.08)

    # Bright cyan horizontal crossbeam (bottom STRICTLY at z = 1.40m, top at z = 1.98m)
    add_box(bm, (3.24, 0.58, 0.58), center=(0, 0, 1.69), mat_idx=0, bevel_width=0.08)
    return make_mesh_object("Dive_Gate", bm, mats)


def build_jump_block():
    """2.2 x 2.2 x 1.5m sunny-gold toy block with recessed cream side panels."""
    mats = ["Mat_Block_Gold", "Mat_Trim_Cream"]
    bm = bmesh.new()
    # Core beveled gold cube (1.5m tall)
    add_box(bm, (2.2, 2.2, 1.50), center=(0, 0, 0.75), mat_idx=0, bevel_width=0.14)
    # Recessed-look cream square panels on all 4 sides + subtle top rim
    for rot_deg in (0, 90, 180, 270):
        ang = math.radians(rot_deg)
        ox, oy = math.sin(ang) * 1.07, math.cos(ang) * 1.07
        add_box(bm, (1.42, 0.10, 0.86), center=(ox, oy, 0.75), mat_idx=1, bevel_width=0.03, rot_z=-ang)
    add_box(bm, (1.58, 1.58, 0.05), center=(0, 0, 1.495), mat_idx=1, bevel_width=0.02)
    return make_mesh_object("Jump_Block", bm, mats)


def build_spawn_pad():
    """Flush 1.6m diameter spawn pad marker (visual only, zero collider)."""
    mats = ["Mat_Trim_Cream", "Mat_Dais_Mint"]
    bm = bmesh.new()
    add_ngon_prism(bm, 0.80, 0.035, sides=16, z_bottom=0.0, angle_offset_deg=0.0, mat_idx_top=0, mat_idx_side=0)
    add_ngon_prism(bm, 0.62, 0.042, sides=16, z_bottom=0.0, angle_offset_deg=0.0, mat_idx_top=1, mat_idx_side=0)
    return make_mesh_object("Spawn_Pad", bm, mats)


def build_outer_decor():
    """Lightweight floating toy cubes & rings outside R=41–50m (visual only)."""
    mats = ["Mat_Gate_Cyan", "Mat_Dais_Mint", "Mat_Block_Gold", "Mat_Pillar_Violet", "Mat_Floor_Cobalt"]
    bm = bmesh.new()
    specs = [
        # (x, y, z, size, mat_idx, rot_z)
        (43.2,  17.4,  7.0, 2.8, 0, 0.4),
        (-43.8, 16.2,  5.5, 2.5, 1, 0.9),
        (28.2, -40.2,  3.8, 2.4, 3, 0.5),
        (-30.6, -39.0, 4.6, 2.6, 4, 1.1),
        (46.8, -13.8,  2.0, 2.1, 2, 0.7),
        (-47.4, -11.4, 7.6, 2.3, 3, 0.3),
        (10.8,  46.8,  6.2, 2.8, 2, 0.6),
        (-13.2, 46.2,  3.0, 2.2, 0, 1.0),
        (38.4,  31.2, -2.0, 1.8, 1, 0.2),
        (-40.2, 29.4, -2.4, 1.9, 4, 0.8),
    ]
    for x, y, z, s, mi, rz in specs:
        add_box(bm, (s, s, s), center=(x, y, z), mat_idx=mi, bevel_width=s * 0.12, rot_z=rz)

    # 2 floating chunky torus rings outside the arena
    for tx, ty, tz, rx, r_maj, r_min, mi in (
        (42.0, -27.0, -0.5, 0.35, 2.1, 0.52, 4),
        (-42.6, 24.6,  2.2, -0.4, 1.9, 0.48, 2),
    ):
        segs, rsegs = 20, 10
        rings = []
        mat_xform = Matrix.Translation((tx, ty, tz)) @ Matrix.Rotation(rx, 4, "X")
        for i in range(segs):
            theta = i * 2.0 * math.pi / segs
            ct, st = math.cos(theta), math.sin(theta)
            ring = []
            for j in range(rsegs):
                phi = j * 2.0 * math.pi / rsegs
                cp, sp = math.cos(phi), math.sin(phi)
                p = Vector(((r_maj + r_min * cp) * ct, (r_maj + r_min * cp) * st, r_min * sp))
                ring.append(bm.verts.new(mat_xform @ p))
            rings.append(ring)
        for i in range(segs):
            ni = (i + 1) % segs
            for j in range(rsegs):
                nj = (j + 1) % rsegs
                f = bm.faces.new([rings[i][j], rings[ni][j], rings[ni][nj], rings[i][nj]])
                f.material_index = mi

    return make_mesh_object("Outer_Decor", bm, mats)


# ---------------------------------------------------------------------------
# Export helpers
# ---------------------------------------------------------------------------

def export_object_fbx(obj, filename):
    bpy.ops.object.select_all(action="DESELECT")
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    out_path = os.path.join(OUT_FBX_DIR, filename)
    bpy.ops.export_scene.fbx(
        filepath=out_path,
        use_selection=True,
        global_scale=1.0,
        apply_unit_scale=True,
        apply_scale_options="FBX_SCALE_ALL",
        axis_forward="-Z",
        axis_up="Y",
        bake_space_transform=True,
        use_mesh_modifiers=True,
        mesh_smooth_type="FACE",
        add_leaf_bones=False,
        path_mode="AUTO",
    )
    tris = sum(max(0, len(p.vertices) - 2) for p in obj.data.polygons)
    print(f"EXPORTED {filename:18s} | verts={len(obj.data.vertices):5d} | tris={tris:5d} | bytes={os.path.getsize(out_path):6d}")


# ---------------------------------------------------------------------------
# Placement layout (matches ArenaSceneBuilder.cs 1:1)
# Blender (x, y, z) where z is up -> Unity (x, z, y)
# ---------------------------------------------------------------------------

def place_preview_instance(proto_obj, name, loc, rot_z_deg=0.0):
    dup = proto_obj.copy()
    dup.name = name
    dup.location = loc
    dup.rotation_euler = (0.0, 0.0, math.radians(rot_z_deg))
    bpy.context.scene.collection.objects.link(dup)
    return dup


def print_clearance_checks():
    items = []
    # 4 jump blocks at R=19.2, cardinal
    for deg in (0, 90, 180, 270):
        a = math.radians(deg)
        items.append((f"Jump_{deg}", math.cos(a) * 19.2, math.sin(a) * 19.2, 1.1))
    # 8 pillars at R=29.5, mid-angles (just inside cream octagon vertices)
    for k in range(8):
        deg = 22.5 + k * 45.0
        a = math.radians(deg)
        items.append((f"Pillar_{int(deg)}", math.cos(a) * 29.5, math.sin(a) * 29.5, 0.9))
    # 4 dive gates at R=15.96, diagonals (centered on teal/green ring)
    for deg in (45, 135, 225, 315):
        a = math.radians(deg)
        items.append((f"Gate_{deg}", math.cos(a) * 15.96, math.sin(a) * 15.96, 1.7))

    min_gap = 999.0
    worst = None
    for i in range(len(items)):
        for j in range(i + 1, len(items)):
            n1, x1, y1, r1 = items[i]
            n2, x2, y2, r2 = items[j]
            d = math.hypot(x2 - x1, y2 - y1)
            gap = d - r1 - r2
            if gap < min_gap:
                min_gap = gap
                worst = (n1, n2, d, gap)
    print(f"MIN CLEARANCE: {worst[0]} <-> {worst[1]} | c2c={worst[2]:.2f}m | approx_gap={worst[3]:.2f}m")


def setup_lighting_and_render(scene):
    # Sky blue background
    world = bpy.data.worlds.new("SkyWorld")
    scene.world = world
    world.use_nodes = True
    bg = world.node_tree.nodes.get("Background")
    if bg:
        bg.inputs["Color"].default_value = hex_to_linear_rgba("#9BD4F0")
        bg.inputs["Strength"].default_value = 0.85

    # Sun key light
    sun_data = bpy.data.lights.new("Sun", type="SUN")
    sun_data.energy = 3.2
    sun_data.color = (1.0, 0.97, 0.90)
    sun_obj = bpy.data.objects.new("Sun", sun_data)
    sun_obj.rotation_euler = (math.radians(48), math.radians(15), math.radians(-35))
    scene.collection.objects.link(sun_obj)

    # Use CYCLES CPU with fast low samples for guaranteed reliable headless rendering
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = 24
    scene.cycles.use_denoising = False
    scene.render.resolution_x = 960
    scene.render.resolution_y = 540
    scene.render.image_settings.file_format = "PNG"
    scene.view_settings.view_transform = "Standard"

    cam_data = bpy.data.cameras.new("PreviewCam")
    cam_obj = bpy.data.objects.new("PreviewCam", cam_data)
    scene.collection.objects.link(cam_obj)
    scene.camera = cam_obj

    def aim_and_render(filename, loc, target, ortho=False, ortho_scale=46.0, lens=32.0):
        cam_obj.location = Vector(loc)
        direction = Vector(target) - cam_obj.location
        cam_obj.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
        cam_data.type = "ORTHO" if ortho else "PERSP"
        if ortho:
            cam_data.ortho_scale = ortho_scale
        else:
            cam_data.lens = lens
        out = os.path.join(RENDER_DIR, filename)
        scene.render.filepath = out
        bpy.ops.render.render(write_still=True)
        print(f"RENDERED {out} ({os.path.getsize(out)} bytes)")

    # 1. 3/4 Elevated Hero Overview
    aim_and_render("blender_overview_3q.png", (44.0, -50.0, 36.0), (0.0, 0.0, 1.5), lens=32.0)

    # 2. Orthographic Top-Down
    aim_and_render("blender_top_down.png", (0.0, -0.01, 70.0), (0.0, 0.0, 0.0), ortho=True, ortho_scale=70.0)

    # 3. Eye-level gameplay angle looking straight through SW dive gate toward Center Dais
    aim_and_render("blender_eye_level.png", (-17.5, -17.5, 3.0), (0.0, 0.0, 1.4), lens=28.0)


def main():
    scene = reset_scene()

    # Build 8 modular prototype meshes
    stadium_base = build_stadium_base()
    center_dais = build_center_dais()
    hub_ramp = build_hub_ramp()
    los_pillar = build_los_pillar()
    dive_gate = build_dive_gate()
    jump_block = build_jump_block()
    spawn_pad = build_spawn_pad()
    outer_decor = build_outer_decor()

    # Export each modular prototype cleanly at origin
    export_object_fbx(stadium_base, "Stadium_Base.fbx")
    export_object_fbx(center_dais, "Center_Dais.fbx")
    export_object_fbx(hub_ramp, "Hub_Ramp.fbx")
    export_object_fbx(los_pillar, "LoS_Pillar.fbx")
    export_object_fbx(dive_gate, "Dive_Gate.fbx")
    export_object_fbx(jump_block, "Jump_Block.fbx")
    export_object_fbx(spawn_pad, "Spawn_Pad.fbx")
    export_object_fbx(outer_decor, "Outer_Decor.fbx")

    print_clearance_checks()

    # Assemble full stadium scene in Blender ONLY for multi-angle preview renders
    for p in (hub_ramp, los_pillar, dive_gate, jump_block, spawn_pad):
        p.hide_render = True

    # 4 Hub Ramps sloping inward toward (0,0,0) on cardinal axes
    for deg in (0, 90, 180, 270):
        a = math.radians(deg)
        r = 11.1  # inner edge at 9.4m (joins 9.6m dais), outer edge at 12.8m
        inst = place_preview_instance(hub_ramp, f"Ramp_{deg}", (math.cos(a) * r, math.sin(a) * r, 0.0), rot_z_deg=deg + 90.0)
        inst.hide_render = False

    # 8 Symmetric LoS Pillars at mid-angles 22.5 + k*45 (just inside cream octagon vertices)
    for k in range(8):
        deg = 22.5 + k * 45.0
        a = math.radians(deg)
        r = 29.5
        inst = place_preview_instance(los_pillar, f"Pillar_{int(deg)}", (math.cos(a) * r, math.sin(a) * r, 0.0), rot_z_deg=deg)
        inst.hide_render = False

    # 4 Dive-Under Gates on diagonals 45, 135, 225, 315 (centered on teal/green ring)
    for deg in (45, 135, 225, 315):
        a = math.radians(deg)
        r = 15.96
        inst = place_preview_instance(dive_gate, f"Gate_{deg}", (math.cos(a) * r, math.sin(a) * r, 0.0), rot_z_deg=deg + 90.0)
        inst.hide_render = False

    # 4 Jumpable Toy Blocks on cardinals at R = 19.2m
    for deg in (0, 90, 180, 270):
        a = math.radians(deg)
        r = 19.2
        inst = place_preview_instance(jump_block, f"Jump_{deg}", (math.cos(a) * r, math.sin(a) * r, 0.0), rot_z_deg=deg)
        inst.hide_render = False

    # 8 Spawn Pads inside the cream octagon line (cardinal + diagonal at R = 26.2m)
    for k in range(8):
        deg = k * 45.0
        a = math.radians(deg)
        r = 26.2
        inst = place_preview_instance(spawn_pad, f"SpawnPad_{int(deg)}", (math.cos(a) * r, math.sin(a) * r, 0.025), rot_z_deg=deg)
        inst.hide_render = False

    setup_lighting_and_render(scene)


if __name__ == "__main__":
    main()

