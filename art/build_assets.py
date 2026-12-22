"""Builds every RTS model, exports .glb files, and renders sidebar icons.

Run from the repo root:
    blender --background --factory-startup --python art/build_assets.py

Conventions the Godot shell relies on:
  * 1 Blender unit = 1 tile, origin at ground centre.
  * Models face Blender -Y, which becomes Godot +Z.
  * Top-level objects are named "Body", and optionally "Turret" or "Cargo".
  * Materials "Team" and "TeamDark" are recoloured per player.
"""
import math
import os
import sys

import bpy
from mathutils import Vector

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MODEL_DIR = os.path.join(ROOT, "src", "Rts.Godot", "Assets", "Models")
ICON_DIR = os.path.join(ROOT, "src", "Rts.Godot", "Assets", "Icons")

# name: (sRGB colour, metallic, roughness, emission strength)
PALETTE = {
    "Team": ((0.22, 0.52, 0.92), 0.2, 0.55, 0),
    "TeamDark": ((0.12, 0.29, 0.55), 0.2, 0.6, 0),
    "Concrete": ((0.58, 0.57, 0.53), 0.0, 0.9, 0),
    "Wall": ((0.74, 0.72, 0.65), 0.0, 0.8, 0),
    "Steel": ((0.45, 0.48, 0.52), 0.7, 0.4, 0),
    "Dark": ((0.14, 0.15, 0.17), 0.4, 0.6, 0),
    "Hazard": ((0.95, 0.70, 0.12), 0.1, 0.6, 0),
    "Glass": ((0.45, 0.85, 0.95), 0.3, 0.15, 0.4),
    "Glow": ((0.35, 0.95, 1.00), 0.0, 0.3, 3.0),
    "Ore": ((0.98, 0.76, 0.10), 0.6, 0.3, 0.25),
    "Skin": ((0.80, 0.58, 0.44), 0.0, 0.8, 0),
    "Cloth": ((0.30, 0.34, 0.24), 0.0, 0.9, 0),
    "Sand": ((0.62, 0.53, 0.36), 0.0, 1.0, 0),
}


def linear(c):
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def material(name):
    mat = bpy.data.materials.get(name)
    if mat:
        return mat
    rgb, metallic, rough, emit = PALETTE[name]
    colour = (*[linear(c) for c in rgb], 1.0)
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes["Principled BSDF"]
    bsdf.inputs["Base Color"].default_value = colour
    bsdf.inputs["Metallic"].default_value = metallic
    bsdf.inputs["Roughness"].default_value = rough
    if emit:
        bsdf.inputs["Emission Color"].default_value = colour
        bsdf.inputs["Emission Strength"].default_value = emit
    return mat


def finish(obj, mat, bevel):
    obj.data.materials.append(material(mat))
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
    if bevel:
        mod = obj.modifiers.new("bevel", "BEVEL")
        mod.width = bevel
        mod.segments = 1
        mod.limit_method = "ANGLE"
        bpy.ops.object.modifier_apply(modifier=mod.name)
    return obj


def box(size, at, mat, bevel=0.02, rot=(0, 0, 0), top=(1, 1)):
    """A box centred on `at`; `top` shrinks the upper face for sloped armour and roofs."""
    bpy.ops.mesh.primitive_cube_add(size=1, location=at)
    obj = bpy.context.object
    for v in obj.data.vertices:
        sx, sy = top if v.co.z > 0 else (1, 1)
        v.co = Vector((v.co.x * size[0] * sx, v.co.y * size[1] * sy, v.co.z * size[2]))
    obj.rotation_euler = rot
    return finish(obj, mat, min(bevel, min(size) * 0.3))


def cyl(radius, height, at, mat, sides=12, top=None, rot=(0, 0, 0), bevel=0.012):
    bpy.ops.mesh.primitive_cone_add(
        vertices=sides, radius1=radius, radius2=radius if top is None else top,
        depth=height, location=at, rotation=rot)
    return finish(bpy.context.object, mat, min(bevel, radius * 0.25))


def ball(radius, at, mat, squash=1.0, detail=2):
    bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=detail, radius=radius, location=at)
    obj = bpy.context.object
    obj.scale = (1, 1, squash)
    return finish(obj, mat, 0)


ALONG_Y = (math.pi / 2, 0, 0)
ALONG_X = (0, math.pi / 2, 0)


def join(name, parts, origin=(0, 0, 0)):
    bpy.ops.object.select_all(action="DESELECT")
    for p in parts:
        p.select_set(True)
    bpy.context.view_layer.objects.active = parts[0]
    if len(parts) > 1:
        bpy.ops.object.join()
    obj = bpy.context.object
    obj.name = obj.data.name = name
    bpy.context.scene.cursor.location = origin
    bpy.ops.object.origin_set(type="ORIGIN_CURSOR")
    return obj


def pad(w, d):
    """Concrete foundation shared by all buildings."""
    return box((w * 0.96, d * 0.96, 0.08), (0, 0, 0.04), "Concrete")


def windows(xs, y, z, width=0.16, height=0.14):
    return [box((width, 0.03, height), (x, y, z), "Glass", 0.005) for x in xs]


# --- Buildings -------------------------------------------------------------

def conyard():
    p = [pad(3, 3)]
    p += [box((1.5, 1.3, 0.7), (-0.55, 0.55, 0.43), "Wall", 0.05),
          box((1.6, 1.4, 0.14), (-0.55, 0.55, 0.85), "Team", 0.04),
          box((0.7, 0.6, 0.32), (-0.75, 0.65, 1.06), "Team", 0.06, top=(0.8, 0.8))]
    p += windows((-1.05, -0.7, -0.35, 0.0), -0.11, 0.5)
    # Assembly deck with hazard edge
    p += [box((1.5, 1.1, 0.1), (0.45, -0.7, 0.13), "Steel"),
          box((1.5, 0.09, 0.03), (0.45, -1.22, 0.19), "Hazard", 0),
          box((0.5, 0.45, 0.3), (0.2, -0.75, 0.33), "TeamDark", 0.05),
          box((0.35, 0.35, 0.2), (0.85, -0.5, 0.28), "Hazard", 0.04)]
    # Crane
    p += [box((0.42, 0.42, 0.16), (0.95, 0.75, 0.16), "Dark"),
          box((0.16, 0.16, 1.55), (0.95, 0.75, 0.95), "Hazard"),
          box((0.3, 0.3, 0.24), (0.95, 0.75, 1.72), "Team", 0.04),
          box((0.11, 1.75, 0.11), (0.95, 0.05, 1.9), "Hazard"),
          box((0.3, 0.3, 0.2), (0.95, 1.05, 1.88), "Dark"),
          cyl(0.012, 0.75, (0.95, -0.7, 1.5), "Dark", 6, bevel=0),
          box((0.2, 0.2, 0.08), (0.95, -0.7, 1.1), "Steel")]
    return [join("Body", p)]


def power_plant():
    p = [pad(2, 2), box((1.6, 0.6, 0.5), (0, -0.5, 0.33), "Wall", 0.05),
         box((1.66, 0.66, 0.1), (0, -0.5, 0.62), "Team", 0.03)]
    p += windows((-0.5, -0.17, 0.17, 0.5), -0.81, 0.34)
    for x in (-0.45, 0.45):
        p += [cyl(0.4, 0.55, (x, 0.35, 0.355), "Concrete", 16, top=0.28),
              cyl(0.28, 0.45, (x, 0.35, 0.85), "Concrete", 16, top=0.33),
              cyl(0.34, 0.09, (x, 0.35, 1.08), "Team", 16),
              cyl(0.27, 0.03, (x, 0.35, 1.13), "Glow", 16, bevel=0)]
    p += [cyl(0.06, 0.9, (0, -0.02, 0.45), "Steel", 8, rot=ALONG_X),
          ball(0.13, (0, -0.5, 0.78), "Glow")]
    return [join("Body", p)]


def refinery():
    p = [pad(3, 2)]
    # Silos on the left, processing hall in the middle, open unload bay at front centre
    for y in (-0.35, 0.4):
        p += [cyl(0.36, 0.95, (-0.95, y, 0.55), "Wall", 16),
              cyl(0.38, 0.1, (-0.95, y, 0.78), "Team", 16),
              cyl(0.36, 0.22, (-0.95, y, 1.13), "Steel", 16, top=0.1)]
    p += [box((1.55, 0.8, 0.7), (0.3, 0.4, 0.43), "Wall", 0.05),
          box((1.65, 0.9, 0.3), (0.3, 0.4, 0.92), "Team", 0.04, top=(0.9, 0.55)),
          cyl(0.11, 0.75, (0.9, 0.55, 1.2), "Dark", 10),
          cyl(0.13, 0.08, (0.9, 0.55, 1.57), "Hazard", 10)]
    p += windows((-0.15, 0.2, 0.55, 0.9), -0.01, 0.55)
    p += [box((0.9, 0.7, 0.04), (0.05, -0.55, 0.1), "Dark", 0),
          box((0.08, 0.7, 0.14), (-0.44, -0.55, 0.15), "Hazard"),
          box((0.08, 0.7, 0.14), (0.54, -0.55, 0.15), "Hazard"),
          box((0.45, 0.6, 0.14), (0.02, -0.2, 0.55), "Steel", rot=(0.55, 0, 0)),
          cyl(0.07, 0.55, (-0.55, 0.4, 0.85), "Steel", 8, rot=ALONG_X)]
    for x, y in ((0.85, -0.55), (1.12, -0.4), (1.0, -0.72)):
        p.append(cyl(0.11, 0.3, (x, y, 0.23), "Ore", 6, top=0.0, bevel=0))
    return [join("Body", p)]


def barracks():
    p = [pad(2, 2), box((1.5, 1.25, 0.55), (0, 0.15, 0.355), "Wall", 0.04),
         box((1.64, 1.36, 0.45), (0, 0.15, 0.85), "Team", 0.02, top=(1, 0.05)),
         box((0.4, 0.14, 0.42), (0, -0.5, 0.29), "Dark"),
         box((0.55, 0.22, 0.07), (0, -0.52, 0.54), "TeamDark")]
    p += windows((-0.52, 0.52), -0.49, 0.4, 0.24, 0.15)
    for x, y in ((-0.6, -0.68), (-0.42, -0.72), (0.42, -0.72), (0.6, -0.68), (-0.51, -0.7)):
        p.append(ball(0.11, (x, y, 0.14), "Sand", 0.6, 1))
    p += [cyl(0.018, 0.9, (0.8, -0.7, 0.53), "Steel", 6, bevel=0),
          box((0.3, 0.025, 0.2), (0.63, -0.7, 0.87), "Team", 0)]
    return [join("Body", p)]


def war_factory():
    p = [pad(3, 3)]
    for x in (-1.08, 1.08):
        p += [box((0.55, 2.3, 0.85), (x, 0.2, 0.5), "Wall", 0.05),
              box((0.63, 2.4, 0.14), (x, 0.2, 0.99), "Team", 0.04)]
        p += [box((0.04, 0.3, 0.2), (x * 1.262, y, 0.6), "Glass", 0.005) for y in (-0.5, 0.1, 0.7)]
    p += [box((1.65, 1.6, 0.9), (0, 0.55, 0.52), "Wall", 0.04),
          box((1.9, 1.75, 0.45), (0, 0.55, 1.19), "TeamDark", 0.03, top=(0.55, 1)),
          box((1.4, 0.05, 0.75), (0, -0.27, 0.46), "Dark", 0),
          box((1.7, 0.16, 0.2), (0, -0.3, 0.93), "Team", 0.03)]
    p += [box((0.19, 0.04, 0.2), (x, -0.39, 0.93), "Hazard", 0, rot=(0, 0.6, 0))
          for x in (-0.55, -0.18, 0.18, 0.55)]
    p += [box((1.4, 1.0, 0.03), (0, -0.85, 0.095), "Steel", 0),
          box((0.06, 1.0, 0.04), (-0.67, -0.85, 0.12), "Hazard", 0),
          box((0.06, 1.0, 0.04), (0.67, -0.85, 0.12), "Hazard", 0)]
    for x in (-1.08, 1.08):
        p += [cyl(0.14, 0.55, (x, 0.95, 1.3), "Dark", 10), cyl(0.16, 0.07, (x, 0.95, 1.56), "Steel", 10)]
    return [join("Body", p)]


def pillbox():
    body = [pad(1, 1), cyl(0.4, 0.3, (0, 0, 0.21), "Concrete", 10, top=0.33)]
    for i in range(10):
        a = i * math.tau / 10
        body.append(ball(0.1, (0.41 * math.cos(a), 0.41 * math.sin(a), 0.12), "Sand", 0.6, 1))
    turret = [ball(0.27, (0, 0, 0.4), "Team", 0.7),
              box((0.3, 0.06, 0.07), (0, -0.25, 0.43), "Dark", 0.01),
              cyl(0.028, 0.3, (-0.07, -0.38, 0.43), "Dark", 8, rot=ALONG_Y, bevel=0),
              cyl(0.028, 0.3, (0.07, -0.38, 0.43), "Dark", 8, rot=ALONG_Y, bevel=0),
              cyl(0.08, 0.05, (0, 0.05, 0.6), "Steel", 8)]
    return [join("Body", body), join("Turret", turret, (0, 0, 0.4))]


def gun_turret():
    body = [pad(1, 1), cyl(0.38, 0.22, (0, 0, 0.19), "Concrete", 8, top=0.3),
            cyl(0.22, 0.2, (0, 0, 0.38), "Steel", 12),
            box((0.14, 0.14, 0.12), (0.3, 0.3, 0.14), "Hazard")]
    turret = [box((0.46, 0.52, 0.26), (0, 0.03, 0.6), "Team", 0.05, top=(0.7, 0.75)),
              box((0.2, 0.14, 0.16), (0, -0.27, 0.6), "TeamDark"),
              cyl(0.055, 0.66, (0, -0.64, 0.61), "Dark", 10, rot=ALONG_Y),
              cyl(0.08, 0.13, (0, -0.94, 0.61), "Dark", 10, rot=ALONG_Y),
              box((0.16, 0.2, 0.08), (0, 0.24, 0.73), "Steel"),
              cyl(0.01, 0.35, (0.16, 0.22, 0.88), "Dark", 5, bevel=0)]
    return [join("Body", body), join("Turret", turret, (0, 0, 0.6))]


# --- Vehicles --------------------------------------------------------------

def tracks(width, length, height):
    parts = []
    for side in (-1, 1):
        x = side * width / 2
        parts.append(box((0.17, length, height), (x, 0, height / 2), "Dark", 0.07))
        for i in range(4):
            y = -length * 0.34 + i * length * 0.227
            parts.append(cyl(height * 0.32, 0.03, (x + side * 0.09, y, height * 0.45), "Steel", 10,
                             rot=ALONG_X, bevel=0))
        parts.append(box((0.2, length * 0.96, 0.035), (x, 0, height + 0.015), "TeamDark", 0.01))
    return parts


def light_tank():
    body = tracks(0.48, 0.8, 0.17) + [
        box((0.42, 0.74, 0.14), (0, 0, 0.2), "Team", 0.04, top=(0.9, 0.85)),
        box((0.3, 0.16, 0.04), (0, 0.24, 0.29), "Dark")]
    for x in (-0.13, 0.13):
        body.append(box((0.07, 0.03, 0.04), (x, -0.36, 0.23), "Glow", 0))
    turret = [box((0.34, 0.38, 0.15), (0, 0.02, 0.35), "Team", 0.04, top=(0.72, 0.72)),
              cyl(0.032, 0.42, (0, -0.37, 0.36), "Dark", 8, rot=ALONG_Y, bevel=0),
              cyl(0.045, 0.07, (0, -0.55, 0.36), "Steel", 8, rot=ALONG_Y, bevel=0),
              cyl(0.07, 0.04, (0.06, 0.08, 0.44), "TeamDark", 10),
              cyl(0.007, 0.3, (-0.11, 0.14, 0.55), "Dark", 5, bevel=0)]
    return [join("Body", body), join("Turret", turret, (0, 0, 0.3))]


def heavy_tank():
    body = tracks(0.62, 0.94, 0.21) + [
        box((0.52, 0.9, 0.19), (0, 0, 0.26), "TeamDark", 0.05, top=(0.92, 0.82)),
        box((0.5, 0.1, 0.11), (0, -0.46, 0.2), "Steel", 0.02, rot=(-0.4, 0, 0)),
        box((0.34, 0.2, 0.05), (0, 0.3, 0.38), "Dark")]
    for x in (-0.14, 0.14):
        body.append(cyl(0.045, 0.14, (x, 0.47, 0.32), "Dark", 8, rot=ALONG_Y))
    turret = [box((0.48, 0.48, 0.21), (0, 0.04, 0.47), "Team", 0.07, top=(0.75, 0.7)),
              box((0.22, 0.1, 0.14), (0, -0.22, 0.47), "Steel"),
              box((0.36, 0.14, 0.12), (0, 0.33, 0.47), "TeamDark"),
              cyl(0.09, 0.06, (0.1, 0.08, 0.6), "TeamDark", 10)]
    for x in (-0.065, 0.065):
        turret += [cyl(0.038, 0.46, (x, -0.47, 0.48), "Dark", 8, rot=ALONG_Y, bevel=0),
                   cyl(0.052, 0.08, (x, -0.68, 0.48), "Dark", 8, rot=ALONG_Y, bevel=0)]
    return [join("Body", body), join("Turret", turret, (0, 0, 0.38))]


def harvester():
    body = tracks(0.6, 0.86, 0.19) + [
        box((0.5, 0.82, 0.14), (0, 0, 0.23), "Steel", 0.03),
        box((0.46, 0.3, 0.26), (0, -0.2, 0.42), "Team", 0.06, top=(0.85, 0.7)),
        box((0.34, 0.03, 0.09), (0, -0.335, 0.45), "Glass", 0.005),
        cyl(0.09, 0.66, (0, -0.5, 0.15), "Hazard", 8, rot=ALONG_X),
        box((0.06, 0.2, 0.07), (-0.24, -0.4, 0.22), "Dark"),
        box((0.06, 0.2, 0.07), (0.24, -0.4, 0.22), "Dark"),
        cyl(0.035, 0.26, (0.19, -0.04, 0.6), "Dark", 8),
        # Open hopper
        box((0.05, 0.46, 0.22), (-0.27, 0.19, 0.41), "Hazard"),
        box((0.05, 0.46, 0.22), (0.27, 0.19, 0.41), "Hazard"),
        box((0.56, 0.05, 0.22), (0, 0.43, 0.41), "Hazard"),
        box((0.56, 0.05, 0.22), (0, -0.04, 0.41), "Hazard")]
    for i in range(6):
        body.append(box((0.04, 0.05, 0.05), (-0.25 + i * 0.1, -0.59, 0.12), "Dark", 0))
    # Cargo origin sits on the hopper floor so the game can scale it upward as it fills.
    cargo = [cyl(0.11, 0.2, (x, y, 0.4), "Ore", 6, top=0.0, bevel=0)
             for x, y in ((-0.12, 0.1), (0.1, 0.12), (-0.05, 0.3), (0.14, 0.3), (0.0, 0.2))]
    cargo.append(box((0.49, 0.42, 0.04), (0, 0.19, 0.32), "Ore", 0))
    return [join("Body", body), join("Cargo", cargo, (0, 0.19, 0.3))]


# --- Infantry --------------------------------------------------------------

def soldier():
    p = []
    for x in (-0.065, 0.065):
        p += [box((0.085, 0.1, 0.22), (x, 0, 0.14), "Cloth"),
              box((0.095, 0.15, 0.06), (x, -0.025, 0.03), "Dark")]
    p += [box((0.25, 0.15, 0.23), (0, 0, 0.36), "Team", 0.035),
          box((0.26, 0.16, 0.04), (0, 0, 0.26), "Dark"),
          box((0.17, 0.09, 0.17), (0, 0.11, 0.37), "Cloth", 0.02),
          ball(0.082, (0, -0.005, 0.55), "Skin"),
          ball(0.103, (0, 0.005, 0.585), "TeamDark", 0.72)]
    for x in (-0.16, 0.16):
        p.append(box((0.065, 0.08, 0.2), (x, -0.04, 0.37), "Team", rot=(-0.5, 0, 0)))
    return p


def infantry():
    p = soldier() + [
        box((0.045, 0.34, 0.06), (0.07, -0.19, 0.35), "Dark", 0.008),
        cyl(0.014, 0.16, (0.07, -0.42, 0.36), "Dark", 6, rot=ALONG_Y, bevel=0),
        box((0.04, 0.05, 0.1), (0.07, -0.14, 0.29), "Dark", 0.006)]
    return [join("Body", p)]


def rocket_infantry():
    p = soldier() + [
        cyl(0.065, 0.52, (0.14, -0.03, 0.55), "Cloth", 10, rot=ALONG_Y),
        cyl(0.078, 0.07, (0.14, -0.3, 0.55), "Dark", 10, rot=ALONG_Y),
        cyl(0.05, 0.1, (0.14, -0.37, 0.55), "Hazard", 8, top=0.0, rot=(math.pi / 2, 0, 0), bevel=0),
        cyl(0.075, 0.08, (0.14, 0.24, 0.55), "Dark", 10, rot=ALONG_Y)]
    return [join("Body", p)]


def ore():
    p = []
    for x, y, r, h, lean in ((0, 0, 0.17, 0.5, 0), (-0.2, 0.14, 0.12, 0.32, -0.3),
                             (0.22, 0.1, 0.11, 0.36, 0.35), (0.08, -0.22, 0.1, 0.27, 0.2),
                             (-0.17, -0.16, 0.09, 0.2, -0.25)):
        p.append(cyl(r, h, (x, y, h * 0.45), "Ore", 5, top=0.0, rot=(0, lean, x * 3), bevel=0))
    return [join("Body", p)]


MODELS = {f.__name__: f for f in (
    conyard, power_plant, refinery, barracks, war_factory, pillbox, gun_turret,
    harvester, light_tank, heavy_tank, infantry, rocket_infantry, ore)}


def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def setup_studio():
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.film_transparent = True
    scene.view_settings.view_transform = "Standard"
    world = bpy.data.worlds.new("w")
    scene.world = world
    world.use_nodes = True
    bg = world.node_tree.nodes["Background"]
    bg.inputs["Color"].default_value = (0.75, 0.8, 0.9, 1)
    bg.inputs["Strength"].default_value = 0.55
    sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", "SUN"))
    sun.data.energy = 3.0
    sun.rotation_euler = (math.radians(42), math.radians(-28), 0)
    scene.collection.objects.link(sun)
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
    cam.data.type = "ORTHO"
    scene.collection.objects.link(cam)
    scene.camera = cam
    return cam


def render_icon(objects, path):
    """Frames the model from the game's three-quarter angle and renders a square icon."""
    cam = setup_studio()
    cam.rotation_euler = (math.radians(55), 0, math.radians(35))
    bpy.context.view_layer.update()
    rot = cam.rotation_euler.to_matrix()
    inv = rot.inverted()
    pts = [inv @ (o.matrix_world @ v.co) for o in objects for v in o.data.vertices]
    lo = Vector([min(p[i] for p in pts) for i in range(3)])
    hi = Vector([max(p[i] for p in pts) for i in range(3)])
    mid = (lo + hi) / 2
    cam.location = rot @ Vector((mid.x, mid.y, hi.z + 5))
    cam.data.ortho_scale = max(hi.x - lo.x, hi.y - lo.y) * 1.08
    scene = bpy.context.scene
    scene.render.resolution_x = scene.render.resolution_y = 256
    scene.render.filepath = path
    bpy.ops.render.render(write_still=True)


def main():
    os.makedirs(MODEL_DIR, exist_ok=True)
    os.makedirs(ICON_DIR, exist_ok=True)
    only = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else list(MODELS)
    for name in only:
        reset()
        objects = MODELS[name]()
        bpy.ops.export_scene.gltf(
            filepath=os.path.join(MODEL_DIR, name + ".glb"), export_format="GLB", export_apply=True)
        render_icon(objects, os.path.join(ICON_DIR, name + ".png"))
        tris = sum(len(p.vertices) - 2 for o in objects for p in o.data.polygons)
        print(f"ASSET {name}: {tris} tris")


main()
