"""Builds every RTS model, exports .glb files, and renders sidebar icons.

Run from the repo root:
    blender --background --factory-startup --python art/build_assets.py

Conventions the Godot shell relies on:
  * 1 Blender unit = 1 tile, origin at ground centre.
  * Models face Blender -Y, which becomes Godot +Z.
  * Top-level objects are named "Body", and optionally "Turret", "Cargo" or "Radar".
  * "Barrel" is a child of "Turret" and slides back when it fires. A bomber's "Bombs" and "Gear" are children of "Body"
    and are hidden when they are used up or retracted.
  * Empties mark where effects appear: "Muzzle" (or "Muzzle1", "Muzzle2") where shots leave, "Exhaust1"/"Exhaust2" and
    "WingL"/"WingR" on the body.
  * Materials "Team" and "TeamDark" are recoloured per player.
"""
import math
import os
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector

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
    "Gun": ((0.60, 0.62, 0.62), 0.35, 0.45, 0),
    "Track": ((0.21, 0.19, 0.17), 0.2, 0.85, 0),
    "Rust": ((0.42, 0.24, 0.15), 0.4, 0.7, 0),
    "Ember": ((1.00, 0.36, 0.06), 0.0, 0.4, 3.0),
    "Hull": ((0.36, 0.39, 0.43), 0.35, 0.5, 0),
    "Canopy": ((0.05, 0.07, 0.10), 0.5, 0.12, 0),
    "Burner": ((1.00, 0.40, 0.08), 0.0, 0.4, 1.8),
    "Flame": ((1.00, 0.82, 0.45), 0.0, 0.4, 3.0),
    "Paint": ((0.88, 0.88, 0.84), 0.0, 0.8, 0),
    "Tarmac": ((0.25, 0.26, 0.28), 0.0, 0.95, 0),
    "Scorch": ((0.15, 0.15, 0.16), 0.0, 1.0, 0),
    "Casing": ((0.66, 0.68, 0.64), 0.3, 0.5, 0),
    "Beacon": ((1.00, 0.20, 0.12), 0.0, 0.4, 3.5),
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


# --- Helpers for armour and aircraft ----------------------------------------

def loft(rings, mat, bevel=0.012):
    """A solid through rings of equally many (x, y, z) points, capped at both ends."""
    n = len(rings[0])
    verts = [p for ring in rings for p in ring]
    faces = [range(n), range(len(verts) - n, len(verts))]
    for k in range(0, len(verts) - n, n):
        faces += [(k + i, k + (i + 1) % n, k + n + (i + 1) % n, k + n + i) for i in range(n)]
    mesh = bpy.data.meshes.new("loft")
    mesh.from_pydata(verts, [], [tuple(f) for f in faces])
    bm = bmesh.new()
    bm.from_mesh(mesh)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new("loft", mesh)
    bpy.context.collection.objects.link(obj)
    bpy.ops.object.select_all(action="DESELECT")
    obj.select_set(True)
    return finish(obj, mat, bevel)


def sym(right):
    """Closes a right-hand (+X) outline, listed front to rear, with its mirror image."""
    return right + [(-x, y) for x, y in reversed(right)]


def rim(front, sides, rear):
    """Per-edge insets for a `sym` outline."""
    return [*sides, rear, *reversed(sides), front]


def inset(outline, d):
    """Moves every edge of a counter-clockwise outline inward; `d` is one distance or one per edge."""
    n = len(outline)
    d = d if isinstance(d, (list, tuple)) else [d] * n
    lines = []
    for i in range(n):
        a, b = Vector(outline[i]), Vector(outline[(i + 1) % n])
        way = (b - a).normalized()
        lines.append((a + Vector((-way.y, way.x)) * d[i], way))
    out = []
    for i in range(n):
        (p, u), (q, v) = lines[i - 1], lines[i]
        t = (q - p).cross(v) / u.cross(v)
        out.append(tuple(p + u * t))
    return out


def armour(outline, levels, mat, bevel=0.012):
    """Stacks insets of one outline at (z, inset) levels, so every sloped face stays flat."""
    return loft([[(x, y, z) for x, y in inset(outline, d)] for z, d in levels], mat, bevel)


def slab(profile, x0, x1, mat, bevel=0.01):
    """A side-view (y, z) profile extruded along X."""
    return loft([[(x, y, z) for y, z in profile] for x in (x0, x1)], mat, bevel)


def patch(corners, s0, s1, t0, t1):
    """The corners of a sub-rectangle of a four-cornered face."""
    a, b, c, d = [Vector(p) for p in corners]
    return [a.lerp(b, s).lerp(d.lerp(c, s), t) for s, t in ((s0, t0), (s1, t0), (s1, t1), (s0, t1))]


def panel(outline, lo, hi, edge, s0=0, s1=1, t0=0, t1=1):
    """A patch on one sloped face of `armour`, between its (z, inset) levels lo and hi."""
    (a, b), (d, c) = [[(*ring[k % len(ring)], z) for k in (edge, edge + 1)]
                      for z, ring in ((z, inset(outline, i)) for z, i in (lo, hi))]
    return patch((a, b, c, d), s0, s1, t0, t1)


def tiles(corners, nu, nv, mat, depth=0.014, gap=0.12):
    """Reactive-armour bricks in an nu by nv grid on a four-cornered patch."""
    a, b, c, d = [Vector(p) for p in corners]
    out = (b - a).cross(d - a).normalized()
    verts, faces = [], []
    for i in range(nu):
        for j in range(nv):
            k = len(verts)
            for lift, g in ((-0.004, gap / 2), (depth, gap / 2 + 0.05)):
                for s, t in ((g, g), (1 - g, g), (1 - g, 1 - g), (g, 1 - g)):
                    s, t = (i + s) / nu, (j + t) / nv
                    verts.append(a.lerp(b, s).lerp(d.lerp(c, s), t) + out * lift)
            faces.append((k + 4, k + 5, k + 6, k + 7))
            faces += [(k + s, k + (s + 1) % 4, k + 4 + (s + 1) % 4, k + 4 + s) for s in range(4)]
    mesh = bpy.data.meshes.new("tiles")
    mesh.from_pydata(verts, [], faces)
    obj = bpy.data.objects.new("tiles", mesh)
    bpy.context.collection.objects.link(obj)
    obj.data.materials.append(material(mat))
    return obj


def mirror(parts):
    """Returns the parts plus copies flipped across X = 0."""
    out = list(parts)
    for p in parts:
        q = p.copy()
        q.data = p.data.copy()
        q.data.transform(Matrix.Diagonal((-1, 1, 1, 1)))
        q.data.flip_normals()
        q.location.x = -p.location.x
        bpy.context.collection.objects.link(q)
        out.append(q)
    return out


def attach(child, parent):
    bpy.context.view_layer.update()
    child.parent = parent
    child.matrix_parent_inverse = parent.matrix_world.inverted()
    return child


def marker(name, at, parent):
    """An empty the game reads as an effect position."""
    obj = bpy.data.objects.new(name, None)
    obj.empty_display_size = 0.05
    obj.location = at
    bpy.context.collection.objects.link(obj)
    return attach(obj, parent)


def solid(verts, faces, mats, bevel=0):
    """A closed mesh from explicit vertices; `mats` is one material name or one per face."""
    names = [mats] * len(faces) if isinstance(mats, str) else mats
    slots = list(dict.fromkeys(names))
    data = bpy.data.meshes.new("solid")
    data.from_pydata([tuple(v) for v in verts], [], faces)
    for poly, name in zip(data.polygons, names):
        poly.material_index = slots.index(name)
    bm = bmesh.new()
    bm.from_mesh(data)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-5)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(data)
    bm.free()
    obj = bpy.data.objects.new("solid", data)
    bpy.context.collection.objects.link(obj)
    for name in slots[:-1]:
        data.materials.append(material(name))
    return finish(obj, slots[-1], bevel)


def skin(rings, mats, caps=None, bevel=0):
    """Skins equal-sized rings of points. `mats` is a name, a name per side strip, or a list of
    strips per segment; `caps` names the first and last end faces."""
    n, last = len(rings[0]), len(rings) - 1
    faces, names = [], []
    for s in range(last):
        row = mats if isinstance(mats, str) or isinstance(mats[0], str) else mats[s]
        for i in range(n):
            j = (i + 1) % n
            faces.append((s * n + i, s * n + j, s * n + n + j, s * n + n + i))
            names.append(row if isinstance(row, str) else row[i])
    caps = caps or (names[0], names[-1])
    faces += [tuple(range(n)), tuple(range(last * n, last * n + n))]
    return solid([p for r in rings for p in r], faces, names + list(caps), bevel)


def turned(profile, at, mats, sides=10, caps=None, pitch=0.0):
    """A lathed shape along Y from (offset, radius) pairs; `mats` may name one material per segment.
    `pitch` tips the -Y end upward."""
    c, s = math.cos(pitch), math.sin(pitch)
    rings = [[(at[0] + r * math.cos(a), at[1] + y * c + r * math.sin(a) * s,
               at[2] - y * s + r * math.sin(a) * c)
              for a in [(i + 0.5) * math.tau / sides for i in range(sides)]] for y, r in profile]
    rows = mats if isinstance(mats, str) else [[m] * sides for m in mats]
    return skin(rings, rows, caps)


def paint(polys, z, mat):
    """Flat upward-facing markings, one face per XY polygon."""
    verts, faces = [], []
    for poly in polys:
        area = sum(a[0] * b[1] - b[0] * a[1] for a, b in zip(poly, poly[1:] + poly[:1]))
        faces.append(tuple(range(len(verts), len(verts) + len(poly))))
        verts += [(x, y, z) for x, y in (poly if area > 0 else poly[::-1])]
    data = bpy.data.meshes.new("paint")
    data.from_pydata(verts, [], faces)
    obj = bpy.data.objects.new("paint", data)
    bpy.context.collection.objects.link(obj)
    return finish(obj, mat, 0)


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
    turret = join("Turret", turret, (0, 0, 0.4))
    return [join("Body", body), turret,
            marker("Muzzle1", (-0.07, -0.54, 0.43), turret), marker("Muzzle2", (0.07, -0.54, 0.43), turret)]


def gun_turret():
    body = [pad(1, 1), cyl(0.38, 0.22, (0, 0, 0.19), "Concrete", 8, top=0.3),
            cyl(0.22, 0.2, (0, 0, 0.38), "Steel", 12),
            box((0.14, 0.14, 0.12), (0.3, 0.3, 0.14), "Hazard")]
    turret = [box((0.46, 0.52, 0.26), (0, 0.03, 0.6), "Team", 0.05, top=(0.7, 0.75)),
              box((0.2, 0.14, 0.16), (0, -0.27, 0.6), "TeamDark"),
              box((0.16, 0.2, 0.08), (0, 0.24, 0.73), "Steel"),
              cyl(0.01, 0.35, (0.16, 0.22, 0.88), "Dark", 5, bevel=0)]
    barrel = [cyl(0.055, 0.66, (0, -0.64, 0.61), "Dark", 10, rot=ALONG_Y),
              cyl(0.08, 0.13, (0, -0.94, 0.61), "Dark", 10, rot=ALONG_Y)]
    turret = join("Turret", turret, (0, 0, 0.6))
    barrel = attach(join("Barrel", barrel, (0, -0.32, 0.61)), turret)
    return [join("Body", body), turret, barrel, marker("Muzzle", (0, -1.01, 0.61), barrel)]


DIGITS = {"1": "BC", "2": "ABGED", "3": "ABGCD", "4": "FGBC"}


def numeral(ch, x, y, w=0.14, h=0.2, t=0.034):
    """Block digit as XY polygons, readable from the front (-Y) side."""
    def bar(x0, y0, x1, y1):
        return [(x + x0, y + y0), (x + x1, y + y0), (x + x1, y + y1), (x + x0, y + y1)]
    m, k = h / 2, t / 2
    bars = {"A": bar(t, h - t, w - t, h), "G": bar(t, m - k, w - t, m + k), "D": bar(t, 0, w - t, t),
            "B": bar(w - t, m, w, h), "C": bar(w - t, 0, w, m), "F": bar(0, m, t, h), "E": bar(0, 0, t, m)}
    return [bars[s] for s in DIGITS[ch]]


def landing_pad(x, y, digit):
    """Flat 1.12 x 1.66 pad; markings sit a few thousandths above the slab."""
    def at(pts):
        return [(x + a, y + b) for a, b in pts]

    def octagon(r):
        return [(r * math.cos(a), r * math.sin(a)) for a in [(i + 0.5) * math.tau / 8 for i in range(8)]]
    p = [box((1.12, 1.66, 0.012), (x, y, 0.082), "Tarmac", 0)]
    ring = list(zip(octagon(0.5), octagon(0.44)))
    p.append(paint([at([a, b, d, c]) for (a, c), (b, d) in zip(ring, ring[1:] + ring[:1])]
                   + [at([(-0.015, b), (0.015, b), (0.015, b + 0.12), (-0.015, b + 0.12)]) for b in (-0.3, -0.1, 0.1)]
                   + numeral(digit, x - 0.41, y - 0.69), 0.098, "Paint"))
    corners = []
    for sx in (-1, 1):
        for a, b, c, d in ((0.27, 0.8, 0.53, 0.74), (0.47, 0.74, 0.53, 0.52), (0.47, -0.5, 0.53, -0.69)):
            corners.append(at([(sx * a, b), (sx * c, b), (sx * c, d), (sx * a, d)]))
    p.append(paint(corners, 0.098, "Team"))
    # Hazard stripes along the front lip, chevrons pointing the way out
    p.append(paint([at([(-0.53 + i * 0.1, -0.8), (-0.48 + i * 0.1, -0.8), (-0.43 + i * 0.1, -0.73),
                        (-0.48 + i * 0.1, -0.73)]) for i in range(10)]
                   + [at([(0, b), (s * 0.13, b + 0.08), (s * 0.13, b + 0.13), (0, b + 0.05)])
                      for b in (-0.7, -0.61) for s in (-1, 1)], 0.098, "Hazard"))
    p.append(paint([at([(s * 0.13 + 0.12 * math.cos(a), 0.65 + 0.1 * math.sin(a))
                        for a in [i * math.tau / 8 for i in range(8)]]) for s in (-1, 1)], 0.093, "Scorch"))
    return p


def airfield():
    p = [pad(5, 3)]
    for i, x in enumerate((-1.8, -0.6, 0.6, 1.8)):
        p += landing_pad(x, -0.45, str(i + 1))
    for x in (-2.38, -1.2, 0.0, 1.2, 2.38):
        p += [cyl(0.018, 0.03, (x, y, 0.095), "Glow", 6, bevel=0) for y in (-1.22, -0.72, -0.22, 0.28)]
    p.append(paint([[(-2.3, 0.45), (2.3, 0.45), (2.3, 0.48), (-2.3, 0.48)]], 0.087, "Hazard"))

    # Vaulted hangar with ribs and half-open doors
    def arch(y, w, wall, rise, base=0.08):
        half = [(math.cos(a), math.sin(a)) for a in [i * math.pi / 8 for i in range(9)]]
        return [(-0.25 + w, y, base)] + [(-0.25 + w * c, y, wall + rise * s) for c, s in half] + [(-0.25 - w, y, base)]
    roof = ["Wall"] + ["Team"] * 8 + ["Wall", "Wall"]
    p.append(skin([arch(0.66, 0.9, 0.36, 0.44), arch(1.38, 0.9, 0.36, 0.44)], roof, ("Wall", "Wall")))
    p += [skin([arch(y, 0.935, 0.36, 0.475), arch(y + 0.06, 0.935, 0.36, 0.475)], "TeamDark")
          for y in (0.62, 0.9, 1.14, 1.36)]
    p += [box((1.34, 0.03, 0.5), (-0.25, 0.61, 0.33), "Dark", 0),
          box((0.3, 0.03, 0.48), (-0.78, 0.59, 0.325), "Steel", 0.006),
          box((0.3, 0.03, 0.48), (0.28, 0.59, 0.325), "Steel", 0.006),
          box((1.42, 0.05, 0.06), (-0.25, 0.595, 0.605), "Hazard", 0.01),
          box((0.6, 0.02, 0.025), (-0.25, 0.59, 0.545), "Glow", 0),
          box((0.18, 0.62, 0.07), (-0.25, 1.03, 0.85), "Steel", 0.015)]
    p += [box((0.02, 0.012, 0.42), (x, 0.57, 0.325), "Dark", 0) for x in (-0.86, -0.7, 0.2, 0.36)]

    # Operations block, control tower and radar pedestal
    p += [box((1.55, 0.72, 0.4), (1.58, 1.02, 0.28), "Wall", 0.03),
          box((1.63, 0.8, 0.09), (1.58, 1.02, 0.505), "Team", 0.025),
          box((0.2, 0.04, 0.28), (1.62, 0.65, 0.22), "Dark", 0),
          box((0.3, 0.14, 0.04), (1.62, 0.62, 0.39), "TeamDark", 0.01),
          box((1.47, 0.64, 0.02), (1.58, 1.02, 0.548), "TeamDark", 0),
          box((0.2, 0.16, 0.09), (1.56, 0.84, 0.595), "Steel", 0.015),
          box((0.14, 0.1, 0.02), (1.56, 0.84, 0.643), "Dark", 0)]
    p += windows((1.95, 2.18), 0.655, 0.32, 0.15, 0.13)

    def octo(r, z, x=1.15, y=1.02):
        return [(x + r * math.cos(a), y + r * math.sin(a), z) for a in [(i + 0.5) * math.tau / 8 for i in range(8)]]
    p += [box((0.34, 0.34, 0.86), (1.15, 1.02, 0.93), "Wall", 0.03, top=(0.82, 0.82)),
          box((0.1, 0.36, 0.7), (1.15, 1.02, 0.88), "TeamDark", 0, top=(1, 0.86)),
          skin([octo(0.17, 1.22), octo(0.27, 1.31), octo(0.27, 1.34), octo(0.27, 1.38)],
               [["Concrete"] * 8, ["Concrete"] * 8, ["Hazard"] * 8]),
          skin([octo(0.23, 1.38), octo(0.285, 1.6)], "Glass"),
          skin([octo(0.33, 1.6), octo(0.33, 1.66), octo(0.2, 1.74)], "Team"),
          cyl(0.012, 0.42, (1.1, 1.08, 1.93), "Dark", 5, bevel=0),
          cyl(0.008, 0.26, (1.24, 1.05, 1.85), "Dark", 5, bevel=0),
          ball(0.032, (1.1, 1.08, 2.15), "Beacon", detail=1)]
    for a, b in zip(octo(0.235, 1.38), octo(0.292, 1.6)):
        mid = (Vector(a) + Vector(b)) / 2
        lean = (Vector(b) - Vector(a)).to_track_quat("Z", "Y").to_euler()
        p.append(box((0.022, 0.022, 0.225), mid, "Dark", 0, rot=tuple(lean)))
    p += [cyl(0.13, 0.05, (1.98, 1.02, 0.57), "Concrete", 10),
          cyl(0.05, 0.12, (1.98, 1.02, 0.64), "Steel", 8)]

    # Aerial mast on the back corner of the roof
    p += [box((0.05, 0.05, 0.95), (2.24, 1.31, 1.0), "Steel", 0, top=(0.4, 0.4)),
          ball(0.026, (2.24, 1.31, 1.5), "Beacon", detail=1)]
    p += [box((w, 0.014, 0.014), (2.24, 1.31, z), "Dark", 0) for w, z in ((0.3, 1.0), (0.24, 1.18), (0.16, 1.34))]

    # Fuel farm: three stacked tanks, pump and manifold
    for x, z in ((-2.09, 0.29), (-1.73, 0.29), (-1.91, 0.585)):
        p.append(turned([(-0.4, 0.06), (-0.35, 0.14), (-0.3, 0.165), (-0.14, 0.17), (-0.02, 0.17), (0.22, 0.17),
                         (0.3, 0.165), (0.35, 0.14), (0.4, 0.06)], (x, 1.02, z),
                        ["Casing"] * 3 + ["Team"] + ["Casing"] * 4, 12))
    p += [box((0.82, 0.08, 0.1), (-1.91, y, 0.13), "Dark", 0.01) for y in (0.8, 1.24)]
    p += [box((0.2, 0.16, 0.24), (-1.4, 0.72, 0.2), "Hazard", 0.02),
          box((0.12, 0.02, 0.08), (-1.4, 0.635, 0.25), "Dark", 0),
          cyl(0.024, 0.66, (-1.78, 0.605, 0.18), "Steel", 6, rot=ALONG_X, bevel=0)]
    p += [cyl(0.024, 0.12, (x, 0.605, 0.23), "Steel", 6, bevel=0) for x in (-2.09, -1.73)]
    # Windsock
    p += [cyl(0.012, 0.85, (-1.38, 1.36, 0.5), "Steel", 6, bevel=0),
          skin([[(-1.4 - d, 1.36 + r * math.cos(a), 0.9 - d * 0.25 + r * math.sin(a))
                 for a in [i * math.tau / 6 for i in range(6)]]
                for d, r in ((0, 0.055), (0.09, 0.048), (0.18, 0.04), (0.27, 0.032))],
               [["Beacon"] * 6, ["Paint"] * 6, ["Beacon"] * 6])]
    # Bomb dolly parked between the tanks and the hangar
    p += [box((0.27, 0.24, 0.05), (-1.375, 1.0, 0.125), "Hazard", 0.01),
          *warhead((-1.44, 0.99, 0.2), 0.34, 0.05), *warhead((-1.31, 0.99, 0.2), 0.34, 0.05)]
    body = join("Body", p)

    c = (1.98, 1.02)
    dish = []
    for i in range(6):
        a = math.radians(-55 + 22 * i)
        x, y = 0.3 * math.sin(a), 0.2 * math.cos(a) - 0.22
        dish.append([(c[0] + x * k, c[1] + y * k + lean, z) for k, z, lean in
                     ((1.0, 0.74, 0.0), (1.0, 0.94, 0.06), (1.09, 0.94, 0.08), (1.09, 0.74, 0.02))])
    radar = [skin(dish, ["Casing", "Team", "Team", "Team"], ("TeamDark", "TeamDark")),
             cyl(0.035, 0.12, (c[0], c[1], 0.74), "Dark", 8),
             box((0.02, 0.22, 0.02), (c[0], c[1] - 0.13, 0.78), "Dark", 0),
             ball(0.03, (c[0], c[1] - 0.24, 0.79), "Hazard", detail=1),
             box((0.1, 0.1, 0.1), (c[0], c[1] + 0.1, 0.78), "Steel", 0.015)]
    return [body, join("Radar", radar, (*c, 0.7))]


def flak_turret():
    body = [pad(1, 1), cyl(0.45, 0.13, (0, 0, 0.145), "Concrete", 12, top=0.38),
            cyl(0.33, 0.1, (0, 0, 0.25), "Dark", 16)]
    for i in range(4):
        a = (i + 0.5) * math.pi / 2
        body.append(box((0.34, 0.12, 0.17), (0.39 * math.cos(a), 0.39 * math.sin(a), 0.165), "Team", 0.02,
                        rot=(0, 0, a - math.pi / 2), top=(0.72, 0.55)))
    body += [box((0.13, 0.1, 0.1), (0.38, 0, 0.13), "Hazard", 0.01),
             box((0.13, 0.1, 0.1), (-0.38, 0.03, 0.13), "Steel", 0.01)]
    body = join("Body", body)

    turret = [cyl(0.31, 0.07, (0, 0, 0.335), "TeamDark", 16),
              box((0.17, 0.34, 0.2), (0, 0.04, 0.46), "Dark", 0.02),
              box((0.18, 0.2, 0.09), (0, 0.17, 0.6), "Team", 0.02, top=(0.8, 0.7))]
    cheek = [(-0.17, 0.36), (0.25, 0.36), (0.22, 0.6), (0.06, 0.72), (-0.08, 0.68)]
    side = [skin([[(x, y, z) for y, z in cheek] for x in (0.11, 0.17)], "Team"),
            cyl(0.13, 0.14, (0.235, 0.06, 0.52), "Steel", 12, rot=ALONG_X, bevel=0.015),
            cyl(0.085, 0.02, (0.31, 0.06, 0.52), "Hazard", 8, rot=ALONG_X, bevel=0),
            cyl(0.03, 0.03, (0.32, 0.06, 0.52), "Dark", 8, rot=ALONG_X, bevel=0)]
    turret += mirror(side)
    # Tracking dish on a rear mast
    pitch = math.radians(35)
    turret += [cyl(0.018, 0.24, (0, 0.24, 0.7), "Dark", 6, bevel=0),
               turned([(0.05, 0.03), (0.01, 0.05), (-0.05, 0.12), (-0.055, 0.105), (-0.01, 0.05), (0.0, 0.02)],
                      (0, 0.24, 0.85), ["Dark", "Casing", "Casing", "Casing", "Steel"], 10, ("Dark", "Dark"), pitch),
               turned([(-0.11, 0.012), (-0.045, 0.012)], (0, 0.24, 0.85), "Beacon", 6, pitch=pitch)]
    turret = join("Turret", turret, (0, 0, 0.3))

    c, s = math.cos(pitch), math.sin(pitch)
    root = (0, -0.05, 0.56)
    barrels = [box((0.2, 0.12, 0.17), root, "Steel", 0.02, rot=(-pitch, 0, 0))]
    for x in (-0.062, 0.062):
        for v in (-0.05, 0.05):
            at = (x, root[1] + v * s, root[2] + v * c)
            tube = [(-0.68, 0.035), (-0.6, 0.023), (-0.55, 0.023), (-0.3, 0.023), (-0.28, 0.035), (0, 0.035)]
            barrels.append(turned(tube, at, ["Dark", "Casing", "Steel", "Dark", "Steel"], 8, ("Dark", "Dark"), pitch))
    barrel = attach(join("Barrel", barrels, root), turret)
    return [body, turret, barrel, marker("Muzzle", (0, root[1] - 0.68 * c, root[2] + 0.68 * s), barrel)]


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


def tank_track(x, width, front, rear, height, wheels, bare, pitch=0.045):
    """One right-hand track: belt, road wheels, and raised links wherever the hull leaves it bare."""
    belt = [(front + height * 0.62, 0), (rear - height * 0.5, 0), (rear, height * 0.45), (rear - 0.03, height),
            (front + 0.04, height), (front, height * 0.62)]
    parts = [slab(belt, x - width / 2, x + width / 2, "Track", 0.008)]
    top = (front + 0.04 + bare, height)
    for (y0, z0), (y1, z1) in ((belt[0], belt[5]), (belt[5], belt[4]), (belt[4], top), (belt[1], belt[2]),
                               (belt[2], belt[3])):
        run = math.hypot(y1 - y0, z1 - z0)
        count = max(1, round(run / pitch))
        for i in range(count):
            t = (i + 0.5) / count
            parts.append(box((width * 1.05, run / count * 0.6, 0.03), (x, y0 + (y1 - y0) * t, z0 + (z1 - z0) * t),
                             "Track", 0, rot=(math.atan2(z1 - z0, y1 - y0), 0, 0)))
    r = height * 0.34
    first, last = front + height * 0.62, rear - height * 0.5
    for i in range(wheels):
        y = first + (last - first) * i / (wheels - 1)
        parts += [cyl(r, 0.02, (x + width / 2 + 0.006, y, r + 0.012), "Dark", 10, rot=ALONG_X, bevel=0),
                  cyl(r * 0.5, 0.02, (x + width / 2 + 0.012, y, r + 0.012), "Steel", 6, rot=ALONG_X, bevel=0)]
    return parts


def smoke_launchers(at, yaw, size):
    """Three tubes on a bracket, thrown forward and out from a turret flank."""
    parts = [box((size * 2.4, size * 7.5, size * 2), (at[0] - size * 1.2, at[1], at[2] - size * 1.4), "Dark", 0,
                 rot=(0, 0, yaw))]
    for i in (-1, 0, 1):
        x, y = at[0] - math.sin(yaw) * i * size * 2.3, at[1] + math.cos(yaw) * i * size * 2.3
        parts.append(cyl(size, size * 4.5, (x, y, at[2]), "Gun", 6, rot=(0, math.radians(55), yaw), bevel=0))
    return parts


def light_tank():
    # Arrowhead hull: the deck is a delta over the tracks, whose front corners stay bare.
    plan = sym([(0.02, -0.46), (0.295, -0.15), (0.30, 0.35), (0.22, 0.42)])
    belt, deck = (0.195, 0), (0.27, rim(0.185, [0.13, 0.03, 0.03], 0.03))
    side = tank_track(0.235, 0.13, -0.41, 0.41, 0.165, 5, 0.2) + [
        tiles(panel(plan, belt, deck, 0, 0.1, 0.96, 0.42, 0.95), 4, 1, "TeamDark"),
        tiles(panel(plan, belt, deck, 0, 0.27, 0.7, 0.08, 0.32), 1, 1, "Dark", 0.01, 0),
        tiles(panel(plan, belt, deck, 0, 0.3, 0.66, 0.15, 0.24), 1, 1, "Glow", 0.015, 0),
        tiles(panel(plan, belt, deck, 3, 0.06, 0.17, 0.3, 0.65), 1, 1, "Ember", 0.01, 0)]
    for y0, y1 in ((-0.14, 0.01), (0.03, 0.18), (0.2, 0.35)):
        side.append(slab([(y0 + 0.035, 0.06), (y1 - 0.012, 0.06), (y1, 0.085), (y1, 0.2), (y0, 0.2), (y0, 0.12)],
                         0.3, 0.325, "Team", 0.006))
        side.append(tiles([(0.325, y0 + 0.02, 0.115), (0.325, y1 - 0.01, 0.095), (0.325, y1 - 0.01, 0.185),
                           (0.325, y0 + 0.015, 0.185)], 2, 1, "Team", 0.01, 0.12))
    side += [box((0.035, 0.05, 0.04), (0.09, -0.36, 0.13), "Gun", 0.006),
             # Steel beak on the arrow tip
             loft([[(0, y, h), (0.09, y + 0.096, h), (0.075, y + 0.11, h), (0, y + 0.035, h)]
                   for y, h in ((-0.475, 0.15), (-0.492, 0.185), (-0.475, 0.215))], "Gun", 0),
             # Exhaust pipes lie half sunk in the rear deck, low enough for the turret to pass over
             cyl(0.027, 0.2, (0.2, 0.34, 0.268), "Rust", 8, rot=(math.pi / 2, 0, -0.15), bevel=0),
             cyl(0.033, 0.02, (0.193, 0.29, 0.268), "Steel", 8, rot=(math.pi / 2, 0, -0.15), bevel=0),
             cyl(0.033, 0.02, (0.206, 0.38, 0.268), "Steel", 8, rot=(math.pi / 2, 0, -0.15), bevel=0),
             cyl(0.029, 0.07, (0.217, 0.455, 0.279), "Rust", 8, top=0.036, rot=(math.radians(-65), 0, -0.15), bevel=0),
             cyl(0.026, 0.006, (0.2216, 0.4866, 0.2937), "Dark", 8, rot=(math.radians(-65), 0, -0.15), bevel=0),
             box((0.05, 0.13, 0.02), (0.235, 0.1, 0.276), "TeamDark", 0.006)]
    body = mirror(side) + [
        armour(sym([(0.02, -0.43), (0.165, -0.27), (0.165, 0.40)]), [(0.05, rim(0.12, [0.09, 0], 0.05)), (0.175, 0)],
               "Dark", 0),
        armour(plan, [(0.16, 0.012), belt, deck], "Team", 0.006),
        box((0.2, 0.12, 0.016), (0, 0.33, 0.272), "Dark", 0),
        box((0.2, 0.03, 0.06), (0, 0.425, 0.21), "Track", 0)]
    body += [box((0.19, 0.012, 0.02), (0, 0.283 + i * 0.024, 0.28), "Steel", 0) for i in range(5)]
    body += [box((0.045, 0.02, 0.07), (-0.07 + i * 0.07, 0.442, 0.21), "Track", 0) for i in range(3)]
    body = join("Body", body)

    z = 0.332
    plan = sym([(0.07, -0.12), (0.19, 0.07), (0.15, 0.27)])
    waist, roof = (0.322, 0), (0.384, rim(0.06, [0.05, 0.035], 0.03))
    # Cheek wedges stand off the shell so a shadow line keeps the arrowhead crisp.
    side = [loft([[(0.055, -0.2, 0.3), (0.2, 0.03, 0.3), (0.2, 0.09, 0.3), (0.055, -0.1, 0.3)],
                  [(0.055, -0.225, 0.325), (0.22, 0.035, 0.325), (0.212, 0.1, 0.325), (0.055, -0.1, 0.325)],
                  [(0.06, -0.15, 0.366), (0.172, 0.04, 0.392), (0.172, 0.09, 0.392), (0.06, -0.09, 0.392)]],
                 "Team", 0.005),
            tiles(panel(plan, waist, roof, 1, 0.42, 0.95, 0.15, 0.85), 3, 1, "TeamDark", 0.012)]
    side += smoke_launchers((0.16, 0.155, 0.387), 0.2, 0.011)
    turret = mirror(side) + [
        cyl(0.15, 0.03, (0, 0.08, 0.28), "Dark", 12, bevel=0),
        armour(plan, [(0.288, 0.05), waist, roof], "Team", 0.006),
        box((0.095, 0.12, 0.07), (0, -0.155, z), "Steel", 0.012, top=(0.8, 0.8)),
        cyl(0.052, 0.022, (0.055, 0.13, 0.392), "TeamDark", 8, bevel=0.006),
        box((0.012, 0.06, 0.012), (0.055, 0.13, 0.406), "Steel", 0),
        box((0.04, 0.06, 0.036), (-0.065, 0.03, 0.397), "Dark", 0.006),
        box((0.03, 0.008, 0.014), (-0.065, -0.001, 0.402), "Glow", 0),
        box((0.1, 0.05, 0.012), (-0.03, 0.2, 0.386), "TeamDark", 0),
        box((0.26, 0.06, 0.05), (0, 0.29, 0.33), "Steel", 0.008),
        cyl(0.028, 0.13, (-0.05, 0.295, 0.37), "Cloth", 8, rot=ALONG_X),
        box((0.08, 0.05, 0.045), (0.07, 0.295, 0.37), "Sand", 0.008),
        cyl(0.005, 0.22, (-0.11, 0.23, 0.48), "Dark", 4, bevel=0)]
    turret = join("Turret", turret, (0, 0.08, 0.275))

    barrel = [cyl(0.034, 0.26, (0, -0.3, z), "Gun", 8, rot=ALONG_Y, bevel=0.005),
              cyl(0.042, 0.09, (0, -0.475, z), "Steel", 8, rot=ALONG_Y, bevel=0.008),
              cyl(0.023, 0.3, (0, -0.64, z), "Gun", 8, rot=ALONG_Y, bevel=0),
              cyl(0.028, 0.02, (0, -0.6, z), "Team", 8, rot=ALONG_Y, bevel=0),
              cyl(0.028, 0.02, (0, -0.64, z), "Team", 8, rot=ALONG_Y, bevel=0),
              box((0.05, 0.13, 0.05), (0, -0.8, z), "Dark", 0),
              box((0.12, 0.032, 0.075), (0, -0.755, z), "Gun", 0.006),
              box((0.12, 0.032, 0.075), (0, -0.805, z), "Gun", 0.006),
              box((0.09, 0.032, 0.065), (0, -0.855, z), "Gun", 0.006),
              cyl(0.02, 0.006, (0, -0.871, z), "Dark", 8, rot=ALONG_Y, bevel=0)]
    barrel = attach(join("Barrel", barrel, (0, -0.21, z)), turret)
    return [body, turret, barrel, marker("Muzzle", (0, -0.875, z), barrel),
            marker("Exhaust1", (0.222, 0.49, 0.296), body), marker("Exhaust2", (-0.222, 0.49, 0.296), body)]


def heavy_tank():
    # Massive tracks run bare ahead of the sponsons, with the glacis sunk between them.
    hull = sym([(0.24, -0.25), (0.42, -0.19), (0.42, 0.44)])
    slope = rim(0.05, [0.06, 0.03], 0.02)
    side = tank_track(0.31, 0.2, -0.43, 0.46, 0.25, 6, 0.2, 0.06)
    for i in range(4):
        y0 = -0.24 + i * 0.178
        y1 = y0 + 0.155
        face = [(0.432, y0 + 0.03, 0.08), (0.432, y1, 0.08), (0.422, y1, 0.27), (0.422, y0, 0.27)]
        side += [loft([[(x - 0.025, y, h) for x, y, h in face], face], "Dark", 0),
                 tiles(face, 1, 2, "TeamDark", 0.016, 0.08)]
    side += [
        # Ram plate half, swept back like a plough and curling forward at the bottom
        loft([[(0, -0.515, 0.04), (0.43, -0.47, 0.04), (0.43, -0.44, 0.04), (0, -0.48, 0.04)],
              [(0, -0.49, 0.13), (0.43, -0.445, 0.13), (0.43, -0.415, 0.13), (0, -0.455, 0.13)],
              [(0, -0.5, 0.25), (0.43, -0.455, 0.23), (0.43, -0.425, 0.23), (0, -0.465, 0.25)]], "Steel", 0),
        loft([[(0, -0.51, 0.235), (0, -0.455, 0.235), (0, -0.455, 0.26), (0, -0.51, 0.26)],
              [(0.435, -0.465, 0.215), (0.435, -0.415, 0.215), (0.435, -0.415, 0.24), (0.435, -0.465, 0.24)]],
             "Gun", 0.005),
        box((0.04, 0.12, 0.05), (0.15, -0.41, 0.15), "Dark", 0),
        # Stacks stop just under the gun line so the turret can swing across them
        cyl(0.06, 0.2, (0.31, 0.43, 0.32), "Rust", 10, rot=(math.radians(-12), 0, 0), bevel=0),
        cyl(0.068, 0.05, (0.31, 0.444, 0.39), "Steel", 10, rot=(math.radians(-12), 0, 0), bevel=0.01),
        cyl(0.048, 0.01, (0.31, 0.4495, 0.4145), "Dark", 10, rot=(math.radians(-12), 0, 0), bevel=0),
        box((0.15, 0.07, 0.12), (0.31, 0.42, 0.24), "Steel", 0.015),
        box((0.06, 0.012, 0.03), (0.16, 0.461, 0.27), "Ember", 0),
        cyl(0.009, 0.3, (0.385, 0.06, 0.345), "Steel", 6, rot=ALONG_Y, bevel=0),
        box((0.08, 0.1, 0.05), (0.35, 0.27, 0.355), "TeamDark", 0.01),
        tiles(panel(hull, (0.275, 0), (0.34, slope), 0, 0.05, 0.95, 0.08, 0.92), 2, 1, "TeamDark", 0.018)]
    for i in range(4):
        x = 0.055 + i * 0.108
        y = -0.5 + x * 0.105
        side.append(loft([[(x - w, y, lo), (x + w, y, lo), (x + w, y, hi), (x - w, y, hi)]
                          for y, w, lo, hi in ((y, 0.036, 0.025, 0.125), (y - 0.045, 0.027, 0.02, 0.08),
                                               (y - 0.08, 0.007, 0.03, 0.045))], "Gun", 0))
    glacis = [(-0.215, -0.435, 0.19), (0.215, -0.435, 0.19), (0.215, -0.22, 0.33), (-0.215, -0.22, 0.33)]
    side += [tiles(patch(glacis, 0.62, 0.94, 0.3, 0.58), 1, 1, "Dark", 0.016, 0),
             tiles(patch(glacis, 0.66, 0.91, 0.36, 0.5), 1, 1, "Ember", 0.022, 0)]
    body = mirror(side) + [
        box((0.42, 0.86, 0.16), (0, 0.03, 0.17), "Dark", 0),
        slab([(-0.42, 0.1), (-0.435, 0.19), (-0.22, 0.33), (0, 0.33), (0, 0.1)], -0.215, 0.215, "TeamDark", 0.006),
        tiles(patch(glacis, 0.03, 0.97, 0.62, 0.98), 5, 1, "TeamDark", 0.018),
        tiles(patch(glacis, 0.39, 0.61, 0.08, 0.58), 1, 3, "Track", 0.022, 0.2),
        armour(hull, [(0.25, 0), (0.275, 0), (0.34, slope)], "TeamDark", 0.006),
        box((0.36, 0.15, 0.02), (0, 0.345, 0.341), "Dark", 0),
        tiles([(0.19, 0.46, 0.12), (-0.19, 0.46, 0.12), (-0.19, 0.46, 0.24), (0.19, 0.46, 0.24)],
              5, 1, "Track", 0.022, 0.2)]
    body += [box((0.35, 0.014, 0.022), (0, 0.29 + i * 0.028, 0.348), "Steel", 0) for i in range(5)]
    body = join("Body", body)

    z = 0.475
    plan = sym([(0.2, -0.2), (0.335, 0.03), (0.23, 0.31)])
    waist, roof = (0.42, 0), (0.525, rim(0.09, [0.06, 0.06], 0.05))
    cheek = [(0.165, -0.31), (0.3, -0.27), (0.375, -0.03), (0.34, 0.05), (0.165, -0.1)]
    base, crown = (0.405, 0), (0.505, 0)
    lid = [(x, y, 0.542) for x, y in ((0.172, -0.262), (0.272, -0.232), (0.336, -0.03), (0.172, -0.085))]
    side = [armour(cheek, [(0.37, 0.03), base, crown, (0.542, [0.05, 0.04, 0.02, 0, 0])], "TeamDark", 0.005),
            tiles(lid, 1, 2, "Team", 0.014, 0.08),
            tiles(panel(cheek, base, crown, 0, 0.04, 0.96, 0, 1), 1, 1, "Team", 0.016, 0.06),
            tiles(panel(cheek, base, crown, 1, 0.02, 0.98, 0, 1), 2, 1, "Team", 0.016, 0.08),
            tiles(panel(plan, waist, roof, 1, 0.3, 0.95, 0.1, 0.8), 3, 1, "TeamDark", 0.018)]
    side += smoke_launchers((0.275, 0.135, 0.525), 0.36, 0.015)
    turret = mirror(side) + [
        cyl(0.24, 0.05, (0, 0.04, 0.35), "Dark", 14, bevel=0),
        armour(plan, [(0.362, 0.06), waist, roof], "TeamDark", 0.006),
        box((0.32, 0.16, 0.13), (0, -0.21, z), "Steel", 0.015, top=(0.92, 0.7)),
        armour(sym([(0.11, -0.07), (0.2, 0.05), (0.14, 0.2)]), [(0.52, 0), (0.54, 0.008)], "Team", 0),
        cyl(0.075, 0.045, (0.09, 0.1, 0.555), "TeamDark", 8, bevel=0.008),
        cyl(0.05, 0.012, (0.09, 0.1, 0.582), "Dark", 8, bevel=0),
        # Roof machine gun
        box((0.03, 0.1, 0.035), (0.09, 0.04, 0.605), "Dark", 0.005),
        cyl(0.009, 0.15, (0.09, -0.07, 0.61), "Gun", 6, rot=ALONG_Y, bevel=0),
        box((0.08, 0.08, 0.05), (-0.1, 0, 0.555), "Dark", 0.008),
        box((0.06, 0.01, 0.02), (-0.1, -0.041, 0.56), "Ember", 0),
        box((0.4, 0.1, 0.09), (0, 0.33, 0.44), "Steel", 0.01),
        cyl(0.038, 0.17, (-0.09, 0.33, 0.5), "Cloth", 8, rot=ALONG_X),
        box((0.13, 0.08, 0.06), (0.1, 0.33, 0.505), "Sand", 0.01),
        cyl(0.006, 0.17, (-0.2, 0.22, 0.6), "Dark", 4, bevel=0)]
    turret = join("Turret", turret, (0, 0.04, 0.335))

    x = 0.092
    side = [cyl(0.05, 0.26, (x, -0.37, z), "Gun", 10, rot=ALONG_Y, bevel=0.006),
            cyl(0.037, 0.36, (x, -0.65, z), "Gun", 10, rot=ALONG_Y, bevel=0),
            cyl(0.043, 0.025, (x, -0.6, z), "Team", 10, rot=ALONG_Y, bevel=0),
            box((0.078, 0.2, 0.074), (x, -0.87, z), "Dark", 0),
            cyl(0.03, 0.006, (x, -0.973, z), "Dark", 8, rot=ALONG_Y, bevel=0)]
    side += [box((0.13, 0.035, 0.1), (x, y, z), "Gun", 0.006) for y in (-0.79, -0.845, -0.9)]
    side.append(box((0.1, 0.035, 0.085), (x, -0.954, z), "Gun", 0.006))
    barrel = attach(join("Barrel", mirror(side), (0, -0.28, z)), turret)
    return [body, turret, barrel,
            marker("Muzzle1", (x, -0.977, z), barrel), marker("Muzzle2", (-x, -0.977, z), barrel),
            marker("Exhaust1", (0.31, 0.452, 0.425), body), marker("Exhaust2", (-0.31, 0.452, 0.425), body)]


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

# --- Aircraft --------------------------------------------------------------

def foil(x, lead, trail, z, t, edge=0.045, flap=0.075):
    """Wing section at span x: leading edge, two top points, trailing edge, two bottom points."""
    a, b = lead + edge, trail - flap
    return [(x, lead, z), (x, a, z + t), (x, b, z + t * 0.8), (x, trail, z),
            (x, b, z - t * 0.6), (x, a, z - t * 0.6)]


def warhead(at, length, radius, body="Casing"):
    """A finned bomb pointing at -Y, centred on `at`."""
    h = length / 2
    p = [turned([(-h, 0.0), (-h * 0.86, radius * 0.42), (-h * 0.52, radius * 0.9), (-h * 0.24, radius),
                 (-h * 0.05, radius), (h * 0.2, radius), (h * 0.62, radius * 0.62), (h * 0.8, radius * 0.4)],
                at, ["Dark", body, "Hazard", body, body, body, "Dark"], 8)]
    for a in (0.25, 0.75, 1.25, 1.75):
        c, s = math.cos(a * math.pi), math.sin(a * math.pi)
        r0, r1, t = radius * 0.3, radius * 1.3, radius * 0.06
        blade = [(r0, h * 0.4), (r1, h * 0.72), (r1, h), (r0, h * 0.9)]
        p.append(skin([[(at[0] + r * c - k * s, at[1] + y, at[2] + r * s + k * c) for r, y in blade]
                       for k in (-t, t)], "Dark"))
    return p


def bomber():
    def ring(y, w, top, zb, zc, zt, low=0.6):
        return [(w * low, y, zb), (w, y, zc), (top, y, zt), (-top, y, zt), (-w, y, zc), (-w * low, y, zb)]

    # Chined fuselage: bare metal sides, the spine carries the owner's colour.
    radome = ["Dark", "Casing", "Casing", "Casing", "Dark", "Dark"]
    bare = ["Dark", "Hull", "Hull", "Hull", "Dark", "Dark"]
    spine = ["Dark", "Hull", "Team", "Hull", "Dark", "Dark"]
    p = [turned([(-0.045, 0.003), (0.03, 0.006)], (0, -0.665, 0.212), "Dark", 5),
         skin([ring(-0.66, 0.006, 0.003, 0.206, 0.212, 0.217), ring(-0.52, 0.036, 0.013, 0.185, 0.21, 0.24),
               ring(-0.38, 0.06, 0.024, 0.155, 0.21, 0.266), ring(-0.14, 0.095, 0.05, 0.13, 0.215, 0.3),
               ring(0.1, 0.11, 0.05, 0.12, 0.22, 0.31), ring(0.38, 0.09, 0.036, 0.13, 0.22, 0.297),
               ring(0.58, 0.026, 0.014, 0.19, 0.215, 0.245)],
              [radome, bare, spine, spine, spine, spine]),
         skin([[(w, y, z0), (w * 0.5, y, z1), (-w * 0.5, y, z1), (-w, y, z0)]
               for y, w, z0, z1 in ((-0.5, 0.008, 0.24, 0.246), (-0.4, 0.034, 0.25, 0.305),
                                    (-0.29, 0.042, 0.265, 0.328), (-0.14, 0.03, 0.29, 0.308))], "Canopy")]
    # Canopy frame, chin sensor and a lift-fan louvre behind the cockpit
    p += [box((0.09, 0.012, 0.068), (0, -0.29, 0.298), "Hull", 0, top=(0.5, 1)),
          ball(0.022, (0, -0.43, 0.165), "Canopy", detail=1)]
    p.append(box((0.084, 0.17, 0.014), (0, -0.01, 0.308), "Dark", 0))
    p += [box((0.074, 0.012, 0.012), (0, -0.07 + i * 0.03, 0.317), "Steel", 0, rot=(0.5, 0, 0)) for i in range(5)]

    # Engine trunks: a real intake cavity in front, a scarfed nozzle behind so its glow shows from above.
    def duct(y, w, h, rake=0.0, x=0.128, z=0.215, cut=0.55):
        pts = [(-w, -h * cut), (-w * cut, -h), (w * cut, -h), (w, -h * cut),
               (w, h * cut), (w * cut, h), (-w * cut, h), (-w, h * cut)]
        return [(x + a, y + rake * b / h, z + b) for a, b in pts]

    side = [skin([duct(-0.05, 0.045, 0.05, -0.03), duct(-0.16, 0.052, 0.062, -0.06),
                  duct(-0.17, 0.064, 0.076, -0.06), duct(-0.03, 0.074, 0.084, -0.05),
                  duct(0.03, 0.076, 0.086, -0.05), duct(0.38, 0.07, 0.08), duct(0.51, 0.06, 0.066)],
                 [[m] * 8 for m in ("Dark", "Steel", "Hull", "TeamDark", "Hull", "Dark")]),
            skin([duct(0.5, 0.055, 0.058), duct(0.6, 0.046, 0.048, -0.03), duct(0.595, 0.036, 0.038, -0.03),
                  duct(0.545, 0.032, 0.034, -0.03), duct(0.544, 0.018, 0.019, -0.03)],
                 [[m] * 8 for m in ("Steel", "Dark", "Burner", "Burner")], ("Dark", "Flame"))]
    side += [box((0.066, 0.016, 0.012), (0.128, 0.16 + i * 0.045, 0.3 - i * 0.0008), "Dark", 0, rot=(0, 0, 0.35))
             for i in range(4)]
    side.append(turned([(-0.1, 0.007), (0.06, 0.009)], (0.088, -0.39, 0.195), "Dark", 6))
    # Cranked delta with a dogtooth leading edge and a W trailing edge
    wing = ["Dark", "Team", "TeamDark", "Dark", "Hull", "Dark"]
    tip = ["Dark", "TeamDark", "TeamDark", "Dark", "Dark", "Dark"]
    side.append(skin([foil(0.05, -0.46, 0.49, 0.215, 0.02), foil(0.19, -0.13, 0.49, 0.215, 0.024),
                      foil(0.3, 0.0, 0.42, 0.215, 0.02), foil(0.385, 0.11, 0.355, 0.215, 0.017),
                      foil(0.39, 0.075, 0.358, 0.215, 0.017), foil(0.452, 0.158, 0.405, 0.215, 0.0145),
                      foil(0.466, 0.177, 0.415, 0.215, 0.0135), foil(0.55, 0.29, 0.48, 0.215, 0.008, 0.03, 0.04)],
                     [wing] * 5 + [["Dark"] * 6, tip]))
    # Panel seams, intake warning flash and formation lights
    side += [box((0.007, 0.36, 0.01), (0.235, 0.205, 0.2355), "Dark", 0),
             box((0.007, 0.21, 0.01), (0.298, 0.108, 0.2335), "Dark", 0, rot=(0, 0, -0.65)),
             box((0.05, 0.018, 0.008), (0.128, -0.125, 0.298), "Hazard", 0),
             box((0.006, 0.1, 0.012), (0.073, -0.35, 0.226), "Glow", 0, rot=(0, 0, -0.22)),
             box((0.012, 0.05, 0.012), (0.556, 0.37, 0.226), "Glow", 0)]
    side.append(turned([(-0.15, 0.002), (-0.1, 0.01), (0.1, 0.01), (0.13, 0.005)], (0.553, 0.38, 0.215), "Dark", 6))
    # Canted tails
    fin = ["Dark", "Team", "TeamDark", "TeamDark", "Team", "Dark"]

    def tail(k, lead, trail, t):
        a, b, x, z = lead + 0.03, trail - 0.05, 0.175 + 0.115 * k, 0.26 + 0.215 * k
        return [(x, lead, z), (x + t, a, z), (x + t, b, z), (x, trail, z), (x - t, b, z), (x - t, a, z)]
    side.append(skin([tail(0, 0.28, 0.6, 0.012), tail(1, 0.54, 0.71, 0.006)], fin))
    stations = ((0.27, 0.05), (0.42, 0.19))
    side += [box((0.018, 0.12, 0.05), (x, y + 0.08, 0.182), "Dark", 0) for x, y in stations]
    body = join("Body", p + mirror(side))

    # Bombs and gear are separate children so the game may hide them; pylons stay on the body.
    bombs = [part for x, y in stations for part in warhead((x, y, 0.137), 0.27, 0.033)]
    bombs = attach(join("Bombs", mirror(bombs)), body)

    leg = [cyl(0.011, 0.13, (0.13, 0.14, 0.095), "Steel", 6, bevel=0),
           cyl(0.036, 0.03, (0.13, 0.14, 0.036), "Dark", 10, rot=ALONG_X, bevel=0.006),
           box((0.008, 0.1, 0.07), (0.175, 0.14, 0.115), "Hull", 0)]
    gear = mirror(leg) + [cyl(0.01, 0.14, (0, -0.34, 0.095), "Steel", 6, bevel=0),
                          cyl(0.032, 0.026, (0, -0.34, 0.032), "Dark", 10, rot=ALONG_X, bevel=0.006)]
    gear = attach(join("Gear", gear), body)
    return [body, bombs, gear,
            marker("Exhaust1", (0.128, 0.59, 0.215), body), marker("Exhaust2", (-0.128, 0.59, 0.215), body),
            marker("WingL", (0.56, 0.38, 0.215), body), marker("WingR", (-0.56, 0.38, 0.215), body)]


def bomb():
    return [join("Body", warhead((0, 0, 0), 0.34, 0.062))]


# --- Infantry and ore -------------------------------------------------------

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
    body = join("Body", p)
    return [body, marker("Muzzle", (0.07, -0.51, 0.36), body)]


def rocket_infantry():
    p = soldier() + [
        cyl(0.065, 0.52, (0.14, -0.03, 0.55), "Cloth", 10, rot=ALONG_Y),
        cyl(0.078, 0.07, (0.14, -0.3, 0.55), "Dark", 10, rot=ALONG_Y),
        cyl(0.05, 0.1, (0.14, -0.37, 0.55), "Hazard", 8, top=0.0, rot=(math.pi / 2, 0, 0), bevel=0),
        cyl(0.075, 0.08, (0.14, 0.24, 0.55), "Dark", 10, rot=ALONG_Y)]
    body = join("Body", p)
    return [body, marker("Muzzle", (0.14, -0.43, 0.55), body)]


def ore():
    p = []
    for x, y, r, h, lean in ((0, 0, 0.17, 0.5, 0), (-0.2, 0.14, 0.12, 0.32, -0.3),
                             (0.22, 0.1, 0.11, 0.36, 0.35), (0.08, -0.22, 0.1, 0.27, 0.2),
                             (-0.17, -0.16, 0.09, 0.2, -0.25)):
        p.append(cyl(r, h, (x, y, h * 0.45), "Ore", 5, top=0.0, rot=(0, lean, x * 3), bevel=0))
    return [join("Body", p)]


MODELS = {f.__name__: f for f in (
    conyard, power_plant, refinery, barracks, war_factory, airfield, pillbox, gun_turret, flak_turret,
    harvester, light_tank, heavy_tank, bomber, bomb, infantry, rocket_infantry, ore)}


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
    pts = [inv @ (o.matrix_world @ v.co) for o in objects if o.type == "MESH" for v in o.data.vertices]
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
        tris = sum(len(p.vertices) - 2 for o in objects if o.type == "MESH" for p in o.data.polygons)
        print(f"ASSET {name}: {tris} tris")


main()
