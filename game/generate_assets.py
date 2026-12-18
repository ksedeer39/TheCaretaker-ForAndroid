# -*- coding: utf-8 -*-
"""
generate_assets.py  —  Blender 3.6 … 4.x

Запуск (з папки проєкту):
    blender --background --python generate_assets.py

Що робить:
  1. Будує процедурні матеріали (потерте дерево, стара тканина, іржавий метал, ...),
     ЗАПІКАЄ їх (bake) у albedo / roughness / normal PNG (assets/textures) і збирає
     з них звичайні Principled-матеріали, які коректно експортуються в glTF.
  2. Створює caretaker.glb (риг + анімації Idle / Walk / Run / Attack).
  3. Створює предмети (окремі файли + items.glb).
  4. Створює меблі й вхідні двері (окремі частини + furniture.glb).
  5. Пише assets/manifest.json з розмірами у системі координат Raylib (Y вгору).

Система координат: Blender (X, Y, Z-up) -> glTF/Raylib (X, Z, -Y).
Тобто "перед" моделей у Blender = -Y  ->  +Z у Raylib. Одиниці = метри.
Початок координат кожної моделі = центр основи (двері: петля).
"""
import bpy
import math
import os
import json
import random
from mathutils import Vector

SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
OUT_DIR = os.path.join(SCRIPT_DIR, "assets")
TEX_DIR = os.path.join(OUT_DIR, "textures")
TEX_SIZE = 384

random.seed(1313)

MAT = {}          # назва -> фінальний матеріал
GROUP = []        # об'єкти поточної збірки
ORIGIN = Vector((0.0, 0.0, 0.0))   # куди ставити origin нових частин
MANIFEST = []


# ===========================================================================
#  ВУЗЛИ ШЕЙДЕРІВ (допоміжні функції)
# ===========================================================================
def rgb(h, a=1.0):
    """'#aabbcc' -> лінійний RGBA."""
    h = h.lstrip('#')
    r, g, b = (int(h[i:i + 2], 16) / 255.0 for i in (0, 2, 4))
    f = lambda c: c ** 2.2
    return (f(r), f(g), f(b), a)


def N(nt, kind, x=0, y=0, **props):
    n = nt.nodes.new(kind)
    n.location = (x, y)
    for k, v in props.items():
        setattr(n, k, v)
    return n


def L(nt, a, b):
    nt.links.new(a, b)


def M(nt, op, a, b=0.5, clamp=False):
    """Math-вузол: a, b — або число, або сокет. Повертає вихідний сокет."""
    n = nt.nodes.new('ShaderNodeMath')
    n.operation = op
    n.use_clamp = clamp
    for i, v in enumerate((a, b)):
        if isinstance(v, (int, float)):
            n.inputs[i].default_value = v
        else:
            L(nt, v, n.inputs[i])
    return n.outputs[0]


def mapping(nt, uv, scale=(1, 1, 1), loc=(0, 0, 0)):
    m = N(nt, 'ShaderNodeMapping')
    L(nt, uv, m.inputs['Vector'])
    m.inputs['Scale'].default_value = scale
    m.inputs['Location'].default_value = loc
    return m.outputs['Vector']


def noise(nt, vec, scale, detail=5.0, rough=0.5, dist=0.0):
    n = N(nt, 'ShaderNodeTexNoise')
    L(nt, vec, n.inputs['Vector'])
    n.inputs['Scale'].default_value = scale
    n.inputs['Detail'].default_value = detail
    n.inputs['Roughness'].default_value = rough
    n.inputs['Distortion'].default_value = dist
    return n.outputs['Fac']


def wave(nt, vec, scale, direction='X', dist=2.0, detail=2.0, kind='BANDS', profile='SIN'):
    w = N(nt, 'ShaderNodeTexWave')
    w.wave_type = kind
    w.bands_direction = direction
    w.wave_profile = profile
    L(nt, vec, w.inputs['Vector'])
    w.inputs['Scale'].default_value = scale
    w.inputs['Distortion'].default_value = dist
    w.inputs['Detail'].default_value = detail
    return w.outputs['Fac']


def voronoi(nt, vec, scale):
    v = N(nt, 'ShaderNodeTexVoronoi')
    L(nt, vec, v.inputs['Vector'])
    v.inputs['Scale'].default_value = scale
    return v.outputs['Distance']


def ramp(nt, fac, stops):
    """ColorRamp зі списку (позиція, RGBA); перша/остання позиції — кінці."""
    r = N(nt, 'ShaderNodeValToRGB')
    els = r.color_ramp.elements
    els[0].position = stops[0][0]
    els[0].color = stops[0][1]
    els[1].position = stops[-1][0]
    els[1].color = stops[-1][1]
    for pos, col in stops[1:-1]:
        e = els.new(pos)
        e.color = col
    L(nt, fac, r.inputs['Fac'])
    return r.outputs['Color']


# ===========================================================================
#  РЕЦЕПТИ ПРОЦЕДУРНИХ МАТЕРІАЛІВ  (повертають color, roughness, height)
# ===========================================================================
def R_wood(dark, mid, light, grain=28.0, rings=0.6):
    def rec(nt, uv):
        mp = mapping(nt, uv, (1.0, grain, 1.0))
        g1 = noise(nt, mp, 2.0, 7.0, 0.55, 0.6)
        w = wave(nt, mp, rings, 'Y', 5.0, 2.0)
        grain_f = M(nt, 'ADD', M(nt, 'MULTIPLY', g1, 0.6), M(nt, 'MULTIPLY', w, 0.4))
        wear = noise(nt, mapping(nt, uv, (1, 1, 1)), 5.0, 8.0, 0.65)
        fac = M(nt, 'ADD', M(nt, 'MULTIPLY', grain_f, 0.65), M(nt, 'MULTIPLY', wear, 0.35), True)
        col = ramp(nt, fac, [(0.0, dark), (0.45, mid), (0.78, light), (1.0, rgb('b9a98a'))])
        rough = M(nt, 'ADD', 0.55, M(nt, 'MULTIPLY', wear, 0.4), True)
        return col, rough, grain_f
    return rec


def R_cloth(light, mid, dark, weave=90.0):
    def rec(nt, uv):
        mp = mapping(nt, uv, (1, 1, 1))
        wa = wave(nt, mp, weave, 'X', 0.0, 0.0)
        wb = wave(nt, mp, weave, 'Y', 0.0, 0.0)
        wv = M(nt, 'MULTIPLY', M(nt, 'ADD', wa, wb), 0.5)
        st = noise(nt, mp, 3.0, 8.0, 0.65, 0.4)
        fo = noise(nt, mp, 10.0, 4.0, 0.5, 0.0)
        fac = M(nt, 'ADD',
                M(nt, 'ADD', M(nt, 'MULTIPLY', st, 0.55), M(nt, 'MULTIPLY', fo, 0.25)),
                M(nt, 'MULTIPLY', wv, 0.2), True)
        col = ramp(nt, fac, [(0.0, dark), (0.5, mid), (1.0, light)])
        rough = M(nt, 'ADD', 0.8, M(nt, 'MULTIPLY', wv, 0.15), True)
        height = M(nt, 'ADD', wv, fo)
        return col, rough, height
    return rec


def R_rust(clean0='2e3033', clean1='5a5d61', rust_a='7a3b1d', rust_b='b4571f'):
    def rec(nt, uv):
        mp = mapping(nt, uv, (1, 1, 1))
        big = noise(nt, mp, 3.5, 8.0, 0.6, 0.3)
        vor = voronoi(nt, mp, 14.0)
        mask = M(nt, 'ADD', M(nt, 'MULTIPLY', big, 0.8),
                 M(nt, 'MULTIPLY', M(nt, 'SUBTRACT', 1.0, vor), 0.2), True)
        col = ramp(nt, mask, [(0.0, rgb(clean0)), (0.40, rgb(clean1)), (0.55, rgb(rust_a)),
                              (0.80, rgb(rust_b)), (1.0, rgb('3a1e0e'))])
        rough = M(nt, 'ADD', 0.4, M(nt, 'MULTIPLY', mask, 0.55), True)
        return col, rough, M(nt, 'ADD', big, vor)
    return rec


def R_noisy(stops, scale=6.0, detail=6.0, rough_lo=0.6, rough_hi=0.9, stretch=(1, 1, 1), dist=0.0):
    def rec(nt, uv):
        mp = mapping(nt, uv, stretch)
        n1 = noise(nt, mp, scale, detail, 0.55, dist)
        n2 = noise(nt, mp, scale * 3.1, 6.0, 0.5)
        fac = M(nt, 'ADD', M(nt, 'MULTIPLY', n1, 0.7), M(nt, 'MULTIPLY', n2, 0.3), True)
        col = ramp(nt, fac, [(p, rgb(c)) for p, c in stops])
        rough = M(nt, 'ADD', rough_lo, M(nt, 'MULTIPLY', n2, rough_hi - rough_lo), True)
        return col, rough, fac
    return rec


def R_striped(stops, scale=14.0, direction='Y', dist=3.0):
    def rec(nt, uv):
        mp = mapping(nt, uv, (1, 1, 1))
        w = wave(nt, mp, scale, direction, dist, 3.0)
        n1 = noise(nt, mp, 8.0, 6.0, 0.55)
        fac = M(nt, 'ADD', M(nt, 'MULTIPLY', w, 0.7), M(nt, 'MULTIPLY', n1, 0.3), True)
        col = ramp(nt, fac, [(p, rgb(c)) for p, c in stops])
        return col, M(nt, 'ADD', 0.35, M(nt, 'MULTIPLY', n1, 0.2), True), fac
    return rec


def R_brick(c1, c2, mortar, scale=6.0, bw=0.5, rh=0.25, offset=0.5, msize=0.03, grime=0.55):
    """Цегла / каміння / плитка: Brick Texture + брудні плями. Повертає color, roughness, height."""
    def rec(nt, uv):
        mp = mapping(nt, uv, (1, 1, 1))
        b = N(nt, 'ShaderNodeTexBrick')
        b.offset = offset
        b.offset_frequency = 2
        b.squash = 1.0
        b.squash_frequency = 2
        L(nt, mp, b.inputs['Vector'])
        b.inputs['Color1'].default_value = c1
        b.inputs['Color2'].default_value = c2
        b.inputs['Mortar'].default_value = mortar
        b.inputs['Scale'].default_value = scale
        b.inputs['Mortar Size'].default_value = msize
        b.inputs['Mortar Smooth'].default_value = 0.15
        b.inputs['Bias'].default_value = 0.0
        b.inputs['Brick Width'].default_value = bw
        b.inputs['Row Height'].default_value = rh
        n1 = noise(nt, mp, 7.0, 8.0, 0.62, 0.3)
        n2 = noise(nt, mp, 26.0, 5.0, 0.5)
        dirt = ramp(nt, M(nt, 'ADD', M(nt, 'MULTIPLY', n1, 0.7), M(nt, 'MULTIPLY', n2, 0.3), True),
                    [(0.0, rgb('4a463f')), (0.5, rgb('b9b4a8')), (1.0, rgb('ffffff'))])
        mix = N(nt, 'ShaderNodeMixRGB')
        mix.blend_type = 'MULTIPLY'
        mix.inputs['Fac'].default_value = grime
        L(nt, b.outputs['Color'], mix.inputs['Color1'])
        L(nt, dirt, mix.inputs['Color2'])
        rough = M(nt, 'ADD', 0.55, M(nt, 'MULTIPLY', n2, 0.35), True)
        height = M(nt, 'ADD', M(nt, 'MULTIPLY', b.outputs['Fac'], 0.7), M(nt, 'MULTIPLY', n1, 0.3))
        return mix.outputs['Color'], rough, height
    return rec



DEFS = {
    # назва: (рецепт, metallic)
    "wood_worn": (R_wood(rgb('2a1b10'), rgb('5e4129'), rgb('8c6a45')), 0.0),
    "wood_dark": (R_wood(rgb('120b07'), rgb('33200f'), rgb('553a22'), 20.0, 0.9), 0.0),
    "cloth_gown": (R_cloth(rgb('d8d2bd'), rgb('a99f84'), rgb('6e644c')), 0.0),
    "cloth_plush": (R_cloth(rgb('9a6a3f'), rgb('6e4624'), rgb('3a2210'), 40.0), 0.0),
    "cloth_plush_light": (R_cloth(rgb('d8b98a'), rgb('b08e5c'), rgb('7a5c34'), 40.0), 0.0),
    "cloth_mattress": (R_cloth(rgb('cfc7ae'), rgb('9d9378'), rgb('5f5740'), 60.0), 0.0),
    "cloth_blanket": (R_cloth(rgb('8a4a44'), rgb('5c2a28'), rgb('2e1414'), 30.0), 0.0),
    "rust_metal": (R_rust(), 0.6),
    "safe_paint": (R_rust('18281f', '2c4a3b', '5a3a1c', '8a5a2a'), 0.5),
    "steel": (R_noisy([(0.0, '2c2f33'), (0.5, '6f757b'), (1.0, 'a7adb3')], 9.0, 6.0, 0.3, 0.6), 0.9),
    "brass": (R_noisy([(0.0, '3d2b0b'), (0.5, 'a67c2a'), (1.0, 'd8b45a')], 8.0, 6.0, 0.3, 0.55), 1.0),
    "rubber_red": (R_noisy([(0.0, '3a0a0a'), (0.5, '7a1414'), (1.0, 'a12626')], 12.0, 4.0, 0.7, 0.9), 0.0),
    "rubber_yellow": (R_noisy([(0.0, '6a5208'), (0.5, 'b8901a'), (1.0, 'dcb830')], 12.0, 4.0, 0.7, 0.9), 0.0),
    "rubber_blue": (R_noisy([(0.0, '0c1a3a'), (0.5, '1d3c7a'), (1.0, '2f5ca8')], 12.0, 4.0, 0.7, 0.9), 0.0),
    "skin_old": (R_noisy([(0.0, '7e6556'), (0.5, 'a98c78'), (1.0, 'c9b09a')], 14.0, 8.0, 0.55, 0.8), 0.0),
    "hair_grey": (R_noisy([(0.0, '6c6c6c'), (0.5, 'b5b5b0'), (1.0, 'e3e3df')], 6.0, 5.0, 0.6, 0.85,
                          stretch=(1, 22, 1)), 0.0),
    "eye_milky": (R_noisy([(0.0, 'aeb7bb'), (0.5, 'd5d9db'), (1.0, 'f2f2ee')], 18.0, 4.0, 0.1, 0.35), 0.0),
    "melon_rind": (R_striped([(0.0, '0f3a14'), (0.5, '2f7a2a'), (1.0, '7fb04a')], 14.0, 'Y', 3.0), 0.0),
    "black": (R_noisy([(0.0, '050505'), (0.5, '121212'), (1.0, '262626')], 10.0, 4.0, 0.5, 0.8), 0.0),
}

# --- додаткові матеріали для великих предметів інтер'єру (меблі / реквізит) ---
DEFS.update({
    "stone_wall": (R_brick(rgb('7a766d'), rgb('5d5a53'), rgb('23211f'), 4.0, 0.7, 0.35, 0.5, 0.05, 0.6), 0.0),
    "tile_white": (R_brick(rgb('d9dcd5'), rgb('c4c8c0'), rgb('6f726b'), 7.0, 1.0, 1.0, 0.0, 0.04, 0.45), 0.0),
    "ceramic": (R_noisy([(0.0, 'a3a7a1'), (0.5, 'dcdfd8'), (1.0, 'f3f5ee')], 4.0, 5.0, 0.18, 0.4), 0.0),
    "enamel_cream": (R_noisy([(0.0, '8c8870'), (0.5, 'c8c3a5'), (1.0, 'e6e0c3')], 5.0, 6.0, 0.28, 0.55), 0.2),
    "car_paint": (R_noisy([(0.0, '15281e'), (0.55, '2a4a39'), (0.85, '3b6450'), (1.0, '6a4326')], 3.0, 8.0, 0.4, 0.75,
                          dist=0.4), 0.4),
    "cloth_sofa": (R_cloth(rgb('6f8058'), rgb('4a5a38'), rgb('232c1c'), 24.0), 0.0),
    "glass": (R_noisy([(0.0, '08141a'), (0.6, '1b3038'), (1.0, '3b5a66')], 3.0, 4.0, 0.08, 0.25), 0.1),
    "feathers": (R_noisy([(0.0, '030307'), (0.5, '121220'), (1.0, '2c2c44')], 7.0, 5.0, 0.35, 0.6,
                         stretch=(1, 18, 1)), 0.0),
    "piano_black": (R_noisy([(0.0, '050506'), (0.5, '121214'), (1.0, '25262a')], 6.0, 4.0, 0.15, 0.4), 0.0),
    "ivory": (R_noisy([(0.0, 'b8b08f'), (0.5, 'e4dcc0'), (1.0, 'f6efd6')], 10.0, 4.0, 0.3, 0.5), 0.0),
    "rope": (R_striped([(0.0, '3a2c18'), (0.5, '8a6f40'), (1.0, 'b49a62')], 46.0, 'Y', 1.0), 0.0),
    "plaster_dirty": (R_noisy([(0.0, '4e4a40'), (0.5, '8d8776'), (1.0, 'b4ad98')], 4.0, 7.0, 0.6, 0.9), 0.0),
})


# ===========================================================================
#  BAKE: процедурний матеріал -> PNG -> звичайний Principled
# ===========================================================================
def reset_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    sc = bpy.context.scene
    sc.render.engine = 'CYCLES'
    sc.cycles.device = 'CPU'
    sc.cycles.samples = 1
    try:
        sc.cycles.use_denoising = False
    except Exception:
        pass
    sc.render.bake.margin = 4
    sc.render.bake.use_pass_direct = False
    sc.render.bake.use_pass_indirect = False
    sc.render.bake.use_pass_color = True
    sc.render.bake.normal_space = 'TANGENT'
    os.makedirs(TEX_DIR, exist_ok=True)


def make_proc_material(name, recipe):
    mat = bpy.data.materials.new(name + "_proc")
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = N(nt, 'ShaderNodeOutputMaterial', 1200, 0)
    bsdf = N(nt, 'ShaderNodeBsdfPrincipled', 900, 0)
    L(nt, bsdf.outputs['BSDF'], out.inputs['Surface'])
    uv = N(nt, 'ShaderNodeTexCoord', -1400, 0)
    color, rough, height = recipe(nt, uv.outputs['UV'])
    L(nt, color, bsdf.inputs['Base Color'])
    L(nt, rough, bsdf.inputs['Roughness'])
    bump = N(nt, 'ShaderNodeBump', 600, -300)
    bump.inputs['Strength'].default_value = 0.7
    bump.inputs['Distance'].default_value = 0.05
    L(nt, height, bump.inputs['Height'])
    L(nt, bump.outputs['Normal'], bsdf.inputs['Normal'])
    return mat


def bake_pass(plane, mat, bake_type, img_name, colorspace):
    img = bpy.data.images.new(img_name, TEX_SIZE, TEX_SIZE, alpha=False)
    img.colorspace_settings.name = colorspace
    nt = mat.node_tree
    node = nt.nodes.new('ShaderNodeTexImage')
    node.image = img
    for n in nt.nodes:
        n.select = False
    node.select = True
    nt.nodes.active = node
    bpy.ops.object.select_all(action='DESELECT')
    plane.select_set(True)
    bpy.context.view_layer.objects.active = plane
    bpy.ops.object.bake(type=bake_type)
    nt.nodes.remove(node)
    img.filepath_raw = os.path.join(TEX_DIR, img_name + ".png")
    img.file_format = 'PNG'
    img.save()
    return img


def make_final(name, albedo, rough, normal, metallic):
    """Фінальний матеріал: лише albedo-текстура (PNG) + постійна шорсткість.
    Гра використовує тільки albedo, а PNG підтримується Raylib завжди (JPEG - не в усіх збірках)."""
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = N(nt, 'ShaderNodeOutputMaterial', 600, 0)
    bsdf = N(nt, 'ShaderNodeBsdfPrincipled', 300, 0)
    L(nt, bsdf.outputs['BSDF'], out.inputs['Surface'])
    t_a = N(nt, 'ShaderNodeTexImage', -500, 200, image=albedo)
    L(nt, t_a.outputs['Color'], bsdf.inputs['Base Color'])
    bsdf.inputs['Roughness'].default_value = 0.65
    bsdf.inputs['Metallic'].default_value = metallic
    return mat


def build_materials():
    bpy.ops.mesh.primitive_plane_add(size=2.0)
    plane = bpy.context.active_object
    for name, (rec, metallic) in DEFS.items():
        proc = make_proc_material(name, rec)
        plane.data.materials.clear()
        plane.data.materials.append(proc)
        a = bake_pass(plane, proc, 'DIFFUSE', name + "_albedo", 'sRGB')
        MAT[name] = make_final(name, a, None, None, metallic)
        bpy.data.materials.remove(proc)
        print("[mat] baked:", name)
    bpy.data.objects.remove(plane, do_unlink=True)


# ===========================================================================
#  ГЕОМЕТРІЯ: примітиви, UV, групи
# ===========================================================================
def begin():
    global GROUP
    GROUP = []


def set_origin(v):
    global ORIGIN
    ORIGIN = Vector(v)


def box_uv(obj, size):
    """Кубічна UV-проєкція: 'size' метрів на одне повторення текстури."""
    if not obj.data.uv_layers:
        obj.data.uv_layers.new()
    bpy.ops.object.mode_set(mode='EDIT')
    bpy.ops.mesh.select_all(action='SELECT')
    bpy.ops.uv.cube_project(cube_size=size)
    bpy.ops.object.mode_set(mode='OBJECT')


def _finish(obj, name, mat, bone, uv, smooth):
    obj.name = name
    obj.data.name = name
    bpy.ops.object.select_all(action='DESELECT')
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
    if smooth:
        bpy.ops.object.shade_smooth()
    obj.data.materials.append(MAT[mat])
    box_uv(obj, uv)
    bpy.context.scene.cursor.location = ORIGIN
    bpy.ops.object.origin_set(type='ORIGIN_CURSOR')
    if bone:
        vg = obj.vertex_groups.new(name=bone)
        vg.add(list(range(len(obj.data.vertices))), 1.0, 'REPLACE')
    GROUP.append(obj)
    return obj


def prim(kind, name, loc, size, mat, rot=(0, 0, 0), bone=None, seg=10, uv=0.5,
         r2=0.0, quat=None, smooth=False):
    """size = повні габарити (X, Y, Z) до повороту. cone: r2 — частка верхнього радіуса."""
    if kind == 'cube':
        bpy.ops.mesh.primitive_cube_add(size=1.0, location=loc)
    elif kind == 'cyl':
        bpy.ops.mesh.primitive_cylinder_add(vertices=seg, radius=0.5, depth=1.0, location=loc)
    elif kind == 'cone':
        bpy.ops.mesh.primitive_cone_add(vertices=seg, radius1=0.5, radius2=0.5 * r2, depth=1.0, location=loc)
    elif kind == 'sphere':
        bpy.ops.mesh.primitive_uv_sphere_add(segments=seg, ring_count=max(4, seg // 2), radius=0.5, location=loc)
    else:
        raise ValueError(kind)
    obj = bpy.context.active_object
    obj.scale = size
    if quat is not None:
        obj.rotation_mode = 'QUATERNION'
        obj.rotation_quaternion = quat
    else:
        obj.rotation_euler = rot
    return _finish(obj, name, mat, bone, uv, smooth)


def torus(name, loc, major, minor, mat, rot=(0, 0, 0), seg=16, bone=None, uv=0.3):
    bpy.ops.mesh.primitive_torus_add(major_segments=seg, minor_segments=6, major_radius=major,
                                     minor_radius=minor, location=loc)
    obj = bpy.context.active_object
    obj.rotation_euler = rot
    return _finish(obj, name, mat, bone, uv, False)


def between(name, p0, p1, r0, mat, r1=None, bone=None, seg=8, uv=0.5):
    """Циліндр/конус між двома точками (r0 біля p0, r1 біля p1)."""
    p0, p1 = Vector(p0), Vector(p1)
    d = p1 - p0
    q = Vector((0, 0, 1)).rotation_difference(d.normalized())
    mid = (p0 + p1) / 2
    if r1 is None or abs(r1 - r0) < 1e-6:
        return prim('cyl', name, mid, (2 * r0, 2 * r0, d.length), mat, quat=q, bone=bone, seg=seg, uv=uv)
    return prim('cone', name, mid, (2 * r0, 2 * r0, d.length), mat, quat=q, bone=bone, seg=seg,
                r2=r1 / r0 if r0 else 0.0, uv=uv)


def join_group(name):
    global GROUP
    objs = GROUP
    GROUP = []
    bpy.ops.object.select_all(action='DESELECT')
    for o in objs:
        o.select_set(True)
    bpy.context.view_layer.objects.active = objs[0]
    if len(objs) > 1:
        bpy.ops.object.join()
    o = bpy.context.active_object
    o.name = name
    o.data.name = name
    return o


# ===========================================================================
#  ЕКСПОРТ
# ===========================================================================
def export_glb(objs, name, animations=False):
    path = os.path.join(OUT_DIR, name + ".glb")
    bpy.ops.object.select_all(action='DESELECT')
    for o in objs:
        o.select_set(True)
    kw = dict(filepath=path, export_format='GLB', use_selection=True, export_yup=True,
              export_materials='EXPORT', export_image_format='AUTO',
              export_cameras=False, export_lights=False)
    if animations:
        kw['export_animations'] = True
        try:
            bpy.ops.export_scene.gltf(export_animation_mode='NLA_TRACKS', **kw)
        except TypeError:
            bpy.ops.export_scene.gltf(export_nla_strips=True, **kw)
    else:
        kw['export_animations'] = False
        bpy.ops.export_scene.gltf(**kw)
    print("[glb]", path)


def record(name, obj):
    d = obj.dimensions
    MANIFEST.append({
        "file": name + ".glb",
        "size_blender_xyz": [round(d.x, 3), round(d.y, 3), round(d.z, 3)],
        "size_raylib_xyz": [round(d.x, 3), round(d.z, 3), round(d.y, 3)],
        "origin_world_blender": [round(v, 3) for v in obj.location],
    })


def export_individual(parts):
    """Кожна частина експортується окремо з origin у (0,0,0) (двері — петля)."""
    for name, obj in parts.items():
        loc = obj.location.copy()
        record(name, obj)
        obj.location = (0, 0, 0)
        export_glb([obj], name)
        obj.location = loc


# ===========================================================================
#  ПЕРСОНАЖ: СТОРОЖИХА
# ===========================================================================
# Права рука = -X, ліва = +X. Кістки вертикальні у площині YZ, тому
# локальна вісь X кістки = світова X (обертання по X = розмах вперед/назад).
# Для кісток, що дивляться ВГОРУ: +X = нахил уперед. Для кісток ВНИЗ: +X = назад.
BONES = {
    "Root": ((0, 0, 0), (0, 0, 0.2), None),
    "Hips": ((0, 0, 0.9), (0, 0, 1.0), "Root"),
    "Spine": ((0, 0, 0.95), (0, -0.05, 1.18), "Hips"),
    "Chest": ((0, -0.05, 1.18), (0, -0.14, 1.40), "Spine"),
    "Neck": ((0, -0.14, 1.40), (0, -0.18, 1.50), "Chest"),
    "Head": ((0, -0.18, 1.50), (0, -0.24, 1.74), "Neck"),
    "UpperArm.L": ((0.22, -0.14, 1.31), (0.22, -0.12, 1.03), "Chest"),
    "LowerArm.L": ((0.22, -0.12, 1.03), (0.22, -0.22, 0.80), "UpperArm.L"),
    "Hand.L": ((0.22, -0.22, 0.80), (0.22, -0.26, 0.72), "LowerArm.L"),
    "UpperArm.R": ((-0.22, -0.14, 1.31), (-0.22, -0.12, 1.03), "Chest"),
    "LowerArm.R": ((-0.22, -0.12, 1.03), (-0.22, -0.22, 0.80), "UpperArm.R"),
    "Hand.R": ((-0.22, -0.22, 0.80), (-0.22, -0.26, 0.72), "LowerArm.R"),
    "Thigh.L": ((0.10, 0, 0.90), (0.10, 0.0, 0.50), "Hips"),
    "Calf.L": ((0.10, 0, 0.50), (0.10, 0.02, 0.10), "Thigh.L"),
    "Foot.L": ((0.10, 0.02, 0.10), (0.10, -0.14, 0.05), "Calf.L"),
    "Thigh.R": ((-0.10, 0, 0.90), (-0.10, 0.0, 0.50), "Hips"),
    "Calf.R": ((-0.10, 0, 0.50), (-0.10, 0.02, 0.10), "Thigh.R"),
    "Foot.R": ((-0.10, 0.02, 0.10), (-0.10, -0.14, 0.05), "Calf.R"),
}


def make_armature(name, bones):
    data = bpy.data.armatures.new(name)
    obj = bpy.data.objects.new(name, data)
    bpy.context.scene.collection.objects.link(obj)
    bpy.ops.object.select_all(action='DESELECT')
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.mode_set(mode='EDIT')
    eb = data.edit_bones
    for bn, (h, t, p) in bones.items():
        b = eb.new(bn)
        b.head = h
        b.tail = t
        if p:
            b.parent = eb[p]
    bpy.ops.object.mode_set(mode='OBJECT')
    return obj


def build_caretaker_mesh():
    begin()
    # --- сорочка ---
    prim('cone', "Gown_Skirt", (0, 0, 0.53), (0.74, 0.62, 0.82), 'cloth_gown', bone="Hips", seg=12, r2=0.5)
    prim('cyl', "Gown_Torso", (0, -0.05, 1.12), (0.36, 0.27, 0.46), 'cloth_gown', bone="Spine", seg=10,
         rot=(0.22, 0, 0))
    prim('sphere', "Gown_Chest", (0, -0.09, 1.28), (0.42, 0.32, 0.34), 'cloth_gown', bone="Chest", seg=10)
    prim('sphere', "Back_Hump", (0, 0.03, 1.34), (0.34, 0.30, 0.30), 'cloth_gown', bone="Chest", seg=10)
    # --- шия і голова ---
    prim('cyl', "Neck", (0, -0.16, 1.46), (0.10, 0.10, 0.14), 'skin_old', bone="Neck", seg=8)
    prim('sphere', "Head", (0, -0.24, 1.60), (0.22, 0.26, 0.28), 'skin_old', bone="Head", seg=12)
    prim('sphere', "Chin", (0, -0.31, 1.50), (0.10, 0.10, 0.08), 'skin_old', bone="Head", seg=8)
    prim('cone', "Nose", (0, -0.385, 1.58), (0.05, 0.05, 0.09), 'skin_old', bone="Head", seg=6,
         rot=(1.5708, 0, 0))
    prim('cube', "Brow", (0, -0.35, 1.665), (0.17, 0.05, 0.025), 'skin_old', bone="Head", rot=(-0.2, 0, 0))
    prim('cube', "Mouth", (0, -0.36, 1.51), (0.07, 0.02, 0.012), 'black', bone="Head")
    for s, tag in ((1, "L"), (-1, "R")):
        prim('sphere', "Socket_" + tag, (0.048 * s, -0.335, 1.62), (0.085, 0.05, 0.085), 'black', bone="Head", seg=8)
        prim('sphere', "Eye_" + tag, (0.048 * s, -0.352, 1.62), (0.06, 0.06, 0.06), 'eye_milky', bone="Head",
             seg=10, smooth=True)
        prim('sphere', "Ear_" + tag, (0.11 * s, -0.22, 1.58), (0.03, 0.05, 0.07), 'skin_old', bone="Head", seg=6)
        between("Strand_" + tag, (0.115 * s, -0.18, 1.60), (0.125 * s, -0.12, 1.30), 0.02, 'hair_grey',
                r1=0.004, bone="Head", seg=5, uv=0.3)
    # --- сиве волосся в пучку ---
    prim('sphere', "Hair_Cap", (0, -0.205, 1.625), (0.245, 0.255, 0.27), 'hair_grey', bone="Head", seg=12)
    prim('sphere', "Hair_Bun", (0, -0.13, 1.77), (0.13, 0.13, 0.11), 'hair_grey', bone="Head", seg=10)
    between("Hair_Pin", (0.08, -0.13, 1.78), (-0.08, -0.13, 1.76), 0.006, 'brass', bone="Head", seg=5, uv=0.2)
    # --- руки (L = +X, R = -X) ---
    for s, tag in ((1, "L"), (-1, "R")):
        sh = (0.22 * s, -0.14, 1.31)
        el = (0.22 * s, -0.12, 1.03)
        wr = (0.22 * s, -0.22, 0.80)
        prim('sphere', "Shoulder_" + tag, sh, (0.12, 0.12, 0.12), 'cloth_gown', bone="UpperArm." + tag, seg=8)
        between("UpperArm_" + tag, sh, el, 0.05, 'cloth_gown', bone="UpperArm." + tag, seg=8)
        between("LowerArm_" + tag, el, wr, 0.036, 'skin_old', r1=0.028, bone="LowerArm." + tag, seg=8)
        prim('sphere', "Hand_" + tag, (0.22 * s, -0.235, 0.775), (0.09, 0.09, 0.09), 'skin_old',
             bone="Hand." + tag, seg=8)
        # ноги
        x = 0.10 * s
        between("Thigh_" + tag, (x, 0, 0.90), (x, 0, 0.50), 0.06, 'skin_old', bone="Thigh." + tag, seg=8)
        between("Calf_" + tag, (x, 0, 0.50), (x, 0.02, 0.10), 0.04, 'skin_old', r1=0.03, bone="Calf." + tag, seg=8)
        prim('cube', "Foot_" + tag, (x, -0.06, 0.05), (0.09, 0.20, 0.07), 'skin_old', bone="Foot." + tag)
    # --- дерев'яна бита в правій руці (Hand.R) ---
    p0 = Vector((-0.22, -0.19, 0.64))
    p1 = Vector((-0.22, -0.57, 1.24))
    between("Bat", p0, p1, 0.022, 'wood_worn', r1=0.05, bone="Hand.R", seg=10, uv=0.4)
    prim('sphere', "Bat_Knob", p0, (0.06, 0.06, 0.06), 'wood_worn', bone="Hand.R", seg=8)
    prim('sphere', "Bat_End", p1, (0.10, 0.10, 0.07), 'wood_worn', bone="Hand.R", seg=8)
    for k in range(4):
        c = p0 + (p1 - p0) * (0.62 + 0.09 * k)
        sx = 1 if k % 2 else -1
        between("Nail_%d" % k, c, c + Vector((0.07 * sx, 0.0, 0.0)), 0.008, 'rust_metal', r1=0.001,
                bone="Hand.R", seg=5, uv=0.2)
    return join_group("Caretaker_Body")


def loco(t, amp, lean, bob, bat_up, arm_amp):
    p = 2 * math.pi * t
    s, c = math.sin(p), math.cos(p)
    th_l, th_r = -amp * s, amp * s
    ca_l, ca_r = 0.9 * amp * max(0.0, c), 0.9 * amp * max(0.0, -c)
    return {
        'Thigh.L': (th_l, 0, 0), 'Thigh.R': (th_r, 0, 0),
        'Calf.L': (ca_l, 0, 0), 'Calf.R': (ca_r, 0, 0),
        'Foot.L': (-0.8 * (th_l + ca_l), 0, 0), 'Foot.R': (-0.8 * (th_r + ca_r), 0, 0),
        'UpperArm.L': (arm_amp * s, 0, 0), 'LowerArm.L': (-0.3, 0, 0),
        'UpperArm.R': (-bat_up * 0.55 + 0.06 * s, 0, 0), 'LowerArm.R': (-bat_up * 0.6, 0, 0),
        'Hand.R': (0.1, 0, 0),
        'Spine': (lean, 0, 0), 'Chest': (lean * 0.6, 0, 0), 'Head': (-lean * 0.5, 0, 0),
        'Hips_loc': (0, bob * abs(s), 0),
    }


def add_action(arm, name, keys):
    """keys = [(кадр, поза)], поза = {кістка: (rx, ry, rz)}, 'Hips_loc': (x, y, z)."""
    ad = arm.animation_data if arm.animation_data else arm.animation_data_create()
    act = bpy.data.actions.new(name)
    ad.action = act
    for fr, pose in keys:
        for bn in BONES:
            pb = arm.pose.bones[bn]
            pb.rotation_mode = 'XYZ'
            pb.rotation_euler = pose.get(bn, (0, 0, 0))
            pb.keyframe_insert('rotation_euler', frame=fr, group=bn)
        hp = arm.pose.bones['Hips']
        hp.location = pose.get('Hips_loc', (0, 0, 0))
        hp.keyframe_insert('location', frame=fr, group='Hips')
    act.use_fake_user = True
    tr = ad.nla_tracks.new()
    tr.name = name
    st = tr.strips.new(name, int(keys[0][0]), act)
    st.name = name
    ad.action = None


def animate_caretaker(arm):
    # Walk: 24 кадри, петля
    add_action(arm, "Walk", [(1 + i, loco(i / 24.0, 0.35, 0.05, 0.02, 0.6, 0.25)) for i in range(25)])
    # Run: 16 кадрів, петля
    add_action(arm, "Run", [(1 + i, loco(i / 16.0, 0.75, 0.30, 0.05, 1.0, 0.5)) for i in range(17)])
    # Idle: дихання, 48 кадрів
    idle = []
    for i in range(9):
        t = i / 8.0
        s = math.sin(2 * math.pi * t)
        pose = loco(0.0, 0.0, 0.05 + 0.02 * s, 0.0, 0.6, 0.0)
        pose['Head'] = (-0.03 + 0.03 * s, 0, 0.04 * s)
        idle.append((1 + i * 6, pose))
    add_action(arm, "Idle", idle)
    # Attack: замах -> удар -> інерція -> повернення
    base = loco(0.0, 0.0, 0.05, 0.0, 0.6, 0.0)
    wind = dict(base)
    wind.update({'UpperArm.R': (-1.0, 0, 0), 'LowerArm.R': (-0.5, 0, 0), 'Hand.R': (-0.1, 0, 0),
                 'Spine': (-0.15, 0, 0), 'Chest': (-0.10, 0, 0),
                 'Thigh.L': (-0.3, 0, 0), 'Thigh.R': (0.2, 0, 0), 'Calf.R': (0.3, 0, 0)})
    strike = dict(base)
    strike.update({'UpperArm.R': (-0.35, 0, 0), 'LowerArm.R': (-0.2, 0, 0), 'Hand.R': (1.0, 0, 0),
                   'Spine': (0.4, 0, 0), 'Chest': (0.3, 0, 0), 'Head': (-0.2, 0, 0),
                   'Thigh.L': (-0.5, 0, 0), 'Thigh.R': (0.3, 0, 0), 'Hips_loc': (0, -0.05, 0)})
    follow = dict(strike)
    follow.update({'UpperArm.R': (-0.2, 0, 0), 'LowerArm.R': (-0.1, 0, 0), 'Hand.R': (1.2, 0, 0),
                   'Spine': (0.5, 0, 0)})
    add_action(arm, "Attack", [(1, base), (9, wind), (12, strike), (17, follow), (25, base)])


def build_caretaker():
    arm = make_armature("CaretakerRig", BONES)
    body = build_caretaker_mesh()
    mod = body.modifiers.new("Armature", 'ARMATURE')
    mod.object = arm
    body.parent = arm
    animate_caretaker(arm)
    record("caretaker", body)
    export_glb([arm, body], "caretaker", animations=True)


# ===========================================================================
#  ПРЕДМЕТИ
# ===========================================================================
def item_hammer():
    between("H_Handle", (0, 0, 0), (0, 0, 0.33), 0.017, 'wood_worn', r1=0.013, seg=8, uv=0.2)
    between("H_Grip", (0, 0, 0.01), (0, 0, 0.14), 0.019, 'rubber_red', seg=8, uv=0.2)
    prim('cube', "H_Head", (0, 0, 0.355), (0.13, 0.04, 0.045), 'rust_metal', uv=0.2)
    between("H_Claw", (-0.065, 0, 0.355), (-0.14, 0, 0.31), 0.02, 'rust_metal', r1=0.004, seg=6, uv=0.2)
    prim('cyl', "H_Face", (0.07, 0, 0.355), (0.05, 0.05, 0.02), 'steel', rot=(0, 1.5708, 0), seg=10, uv=0.2)


def item_pliers():
    for s, tag in ((1, "A"), (-1, "B")):
        between("P_Grip_" + tag, (-0.035 * s, 0, 0.0), (-0.014 * s, 0, 0.085), 0.012, 'rubber_red', seg=8, uv=0.2)
        between("P_Arm_" + tag, (-0.014 * s, 0, 0.085), (0.03 * s, 0, 0.21), 0.008, 'steel', r1=0.004, seg=6, uv=0.2)
        prim('cube', "P_Blade_" + tag, (0.012 * s, 0, 0.19), (0.012, 0.012, 0.05), 'steel', rot=(0, 0.35 * s, 0), uv=0.2)
    prim('cyl', "P_Pivot", (0, 0, 0.125), (0.022, 0.022, 0.026), 'rust_metal', rot=(1.5708, 0, 0), seg=8, uv=0.2)


def item_master_key():
    torus("MK_Ring", (0, 0, 0.0), 0.024, 0.006, 'brass', rot=(1.5708, 0, 0), seg=14, uv=0.1)
    between("MK_Shaft", (0, 0, 0.028), (0, 0, 0.17), 0.006, 'brass', seg=8, uv=0.1)
    prim('cyl', "MK_Collar", (0, 0, 0.045), (0.02, 0.02, 0.012), 'brass', seg=8, uv=0.1)
    prim('cube', "MK_Bit1", (0.016, 0, 0.15), (0.028, 0.004, 0.016), 'brass', uv=0.1)
    prim('cube', "MK_Bit2", (0.012, 0, 0.12), (0.02, 0.004, 0.012), 'brass', uv=0.1)
    prim('cube', "MK_Bit3", (0.018, 0, 0.095), (0.032, 0.004, 0.014), 'brass', uv=0.1)


def item_safe_key():
    prim('cube', "SK_Head", (0, 0, 0.0), (0.04, 0.007, 0.04), 'steel', uv=0.1)
    prim('cube', "SK_Hole", (0, -0.002, 0.0), (0.014, 0.009, 0.014), 'black', uv=0.1)
    between("SK_Shaft", (0, 0, 0.02), (0, 0, 0.11), 0.005, 'steel', seg=6, uv=0.1)
    prim('cube', "SK_Tooth1", (0.012, 0, 0.1), (0.022, 0.004, 0.012), 'steel', uv=0.1)
    prim('cube', "SK_Tooth2", (-0.01, 0, 0.082), (0.018, 0.004, 0.012), 'steel', uv=0.1)


def item_screwdriver():
    prim('cyl', "SD_Handle", (0, 0, 0.055), (0.032, 0.032, 0.11), 'rubber_yellow', seg=6, uv=0.2)
    prim('cyl', "SD_Collar", (0, 0, 0.115), (0.02, 0.02, 0.012), 'steel', seg=8, uv=0.2)
    between("SD_Shaft", (0, 0, 0.12), (0, 0, 0.26), 0.004, 'steel', seg=6, uv=0.2)
    prim('cube', "SD_Tip", (0, 0, 0.262), (0.011, 0.002, 0.012), 'steel', uv=0.2)


def gear(name, cx, cy, r, teeth, thick, mat, phase=0.0):
    prim('cyl', name + "_disc", (cx, cy, thick / 2), (2 * r, 2 * r, thick), mat, seg=teeth * 2, uv=0.2)
    for i in range(teeth):
        a = phase + i * 2 * math.pi / teeth
        prim('cube', "%s_t%d" % (name, i), (cx + (r + 0.005) * math.cos(a), cy + (r + 0.005) * math.sin(a), thick / 2),
             (0.014, 0.016, thick), mat, rot=(0, 0, a), uv=0.2)
    prim('cyl', name + "_axle", (cx, cy, thick / 2), (0.016, 0.016, thick * 1.8), 'steel', seg=8, uv=0.2)


def item_cogwheels():
    gear("G1", 0.0, 0.0, 0.07, 14, 0.015, 'brass')
    gear("G2", 0.128, 0.0, 0.05, 10, 0.015, 'rust_metal', phase=math.pi / 10)
    gear("G3", 0.055, 0.108, 0.04, 8, 0.015, 'steel', phase=0.2)


def item_melon():
    prim('sphere', "Melon", (0, 0, 0.18), (0.40, 0.40, 0.36), 'melon_rind', seg=20, smooth=True, uv=0.4)
    between("Melon_Stem", (0, 0, 0.35), (0.02, 0, 0.41), 0.012, 'wood_dark', r1=0.008, seg=6, uv=0.1)


def item_teddy():
    prim('sphere', "T_Body", (0, 0, 0.14), (0.26, 0.22, 0.28), 'cloth_plush', seg=10, smooth=True, uv=0.2)
    prim('sphere', "T_Belly", (0, -0.085, 0.13), (0.16, 0.08, 0.17), 'cloth_plush_light', seg=8, smooth=True, uv=0.2)
    prim('sphere', "T_Head", (0, 0, 0.32), (0.22, 0.20, 0.20), 'cloth_plush', seg=10, smooth=True, uv=0.2)
    prim('sphere', "T_Snout", (0, -0.09, 0.30), (0.10, 0.08, 0.08), 'cloth_plush_light', seg=8, smooth=True, uv=0.2)
    prim('sphere', "T_Nose", (0, -0.13, 0.315), (0.035, 0.025, 0.025), 'black', seg=6, uv=0.1)
    for s, tag in ((1, "L"), (-1, "R")):
        prim('sphere', "T_Ear_" + tag, (0.085 * s, 0.0, 0.415), (0.075, 0.05, 0.075), 'cloth_plush', seg=8, uv=0.2)
        prim('sphere', "T_Eye_" + tag, (0.04 * s, -0.095, 0.345), (0.03, 0.03, 0.03), 'black', seg=6, uv=0.1)
        between("T_Arm_" + tag, (0.1 * s, -0.01, 0.2), (0.16 * s, -0.08, 0.15), 0.035, 'cloth_plush', r1=0.03, seg=8, uv=0.2)
        between("T_Leg_" + tag, (0.07 * s, -0.04, 0.07), (0.08 * s, -0.17, 0.06), 0.045, 'cloth_plush', r1=0.04, seg=8, uv=0.2)
        prim('sphere', "T_Paw_" + tag, (0.08 * s, -0.18, 0.06), (0.07, 0.05, 0.06), 'cloth_plush_light', seg=8, uv=0.2)
    prim('cube', "T_Patch", (0.08, -0.095, 0.07), (0.05, 0.006, 0.05), 'cloth_blanket', uv=0.1)


def item_bear_trap():
    prim('cyl', "BT_Plate", (0, 0, 0.0075), (0.40, 0.40, 0.015), 'rust_metal', seg=16, uv=0.3)
    prim('cyl', "BT_Trigger", (0, 0, 0.02), (0.08, 0.08, 0.012), 'steel', seg=10, uv=0.2)
    n = 8
    for sgn, tag in ((1, "N"), (-1, "S")):
        for i in range(n):
            ang = (i + 0.5) / n * math.pi
            x, y = 0.17 * math.cos(ang), sgn * 0.17 * math.sin(ang)
            tang = ang + math.pi / 2 if sgn > 0 else -(ang + math.pi / 2)
            prim('cube', "BT_Jaw_%s%d" % (tag, i), (x, y, 0.03), (0.03, 0.075, 0.012), 'rust_metal',
                 rot=(0, 0, tang), uv=0.2)
            xi, yi = 0.15 * math.cos(ang), sgn * 0.15 * math.sin(ang)
            prim('cone', "BT_Tooth_%s%d" % (tag, i), (xi, yi, 0.05), (0.014, 0.014, 0.04), 'steel', seg=5, uv=0.1)
    for s, tag in ((1, "E"), (-1, "W")):
        prim('cube', "BT_Hinge_" + tag, (0.18 * s, 0, 0.025), (0.04, 0.06, 0.035), 'steel', uv=0.2)
        between("BT_Spring_" + tag, (0.205 * s, -0.1, 0.03), (0.205 * s, 0.1, 0.03), 0.012, 'steel', seg=6, uv=0.1)
    for i in range(4):
        torus("BT_Chain_%d" % i, (0.0 + 0.0, 0.23 + 0.04 * i, 0.01), 0.016, 0.004, 'steel',
              rot=(0, 1.5708 * (i % 2), 0), seg=8, uv=0.1)


ITEM_BUILDERS = [
    ("hammer", item_hammer), ("cutting_pliers", item_pliers), ("master_key", item_master_key),
    ("safe_key", item_safe_key), ("screwdriver", item_screwdriver), ("cogwheels", item_cogwheels),
    ("melon", item_melon), ("teddy", item_teddy), ("bear_trap", item_bear_trap),
]


def build_items():
    objs = []
    for name, fn in ITEM_BUILDERS:
        begin()
        set_origin((0, 0, 0))
        fn()
        o = join_group(name)
        record(name, o)
        export_glb([o], name)
        objs.append(o)
    for i, o in enumerate(objs):
        o.location.x = i * 0.7
    export_glb(objs, "items")


# ===========================================================================
#  МЕБЛІ
# ===========================================================================
def furn_bed():
    """Ліжко 1.1 x 2.0 м, просвіт під ліжком 0.40 м (можна ховатися)."""
    begin()
    for sx in (1, -1):
        for sy in (1, -1):
            prim('cube', "Bed_Leg", (0.52 * sx, 0.95 * sy, 0.21), (0.07, 0.07, 0.42), 'wood_dark')
    for sx in (1, -1):
        prim('cube', "Bed_Rail", (0.52 * sx, 0, 0.45), (0.05, 1.9, 0.14), 'wood_dark')
    prim('cube', "Bed_Head", (0, 0.97, 0.65), (1.1, 0.06, 0.55), 'wood_dark')
    prim('cube', "Bed_Foot", (0, -0.97, 0.55), (1.1, 0.06, 0.30), 'wood_dark')
    for i in range(5):
        prim('cube', "Bed_Slat", (0, -0.7 + i * 0.35, 0.43), (1.0, 0.08, 0.02), 'wood_worn')
    prim('cube', "Mattress", (0, 0, 0.61), (1.0, 1.85, 0.18), 'cloth_mattress')
    prim('sphere', "Pillow", (0, 0.7, 0.76), (0.55, 0.32, 0.14), 'cloth_mattress', seg=8, smooth=True)
    prim('cube', "Blanket", (0, -0.3, 0.72), (1.02, 1.0, 0.05), 'cloth_blanket')
    return {"bed": join_group("bed")}


def furn_wardrobe():
    parts = {}
    begin()
    prim('cube', "W_Back", (0, 0.26, 1.0), (1.2, 0.03, 2.0), 'wood_dark')
    for s in (1, -1):
        prim('cube', "W_Side", (0.58 * s, 0, 1.0), (0.04, 0.55, 2.0), 'wood_dark')
    prim('cube', "W_Top", (0, 0, 1.98), (1.2, 0.55, 0.04), 'wood_dark')
    prim('cube', "W_Bottom", (0, 0, 0.12), (1.12, 0.5, 0.04), 'wood_dark')
    prim('cube', "W_Plinth", (0, -0.02, 0.05), (1.2, 0.5, 0.1), 'wood_dark')
    prim('cyl', "W_Rail", (0, 0.0, 1.8), (0.03, 0.03, 1.1), 'steel', rot=(0, 1.5708, 0), seg=8)
    for i in range(3):
        prim('cube', "W_Hanger", (-0.3 + i * 0.3, 0, 1.7), (0.02, 0.2, 0.2), 'wood_worn')
    parts["wardrobe_body"] = join_group("wardrobe_body")
    for s, tag in ((1, "l"), (-1, "r")):
        hinge = Vector((0.6 * s, -0.275, 0))
        set_origin(hinge)
        begin()
        cx = hinge.x - s * 0.30
        prim('cube', "WD_Leaf", (cx, -0.275, 1.0), (0.58, 0.03, 1.88), 'wood_dark')
        prim('cube', "WD_Panel_Up", (cx, -0.295, 1.45), (0.4, 0.012, 0.6), 'wood_worn')
        prim('cube', "WD_Panel_Dn", (cx, -0.295, 0.62), (0.4, 0.012, 0.6), 'wood_worn')
        prim('sphere', "WD_Knob", (hinge.x - s * 0.52, -0.3, 1.0), (0.04, 0.04, 0.04), 'brass', seg=8, uv=0.1)
        parts["wardrobe_door_" + tag] = join_group("wardrobe_door_" + tag)
    set_origin((0, 0, 0))
    return parts


def furn_chest():
    parts = {}
    begin()
    prim('cube', "C_Body", (0, 0, 0.21), (0.9, 0.5, 0.42), 'wood_worn')
    for s in (1, -1):
        prim('cube', "C_Band", (0.3 * s, 0, 0.21), (0.07, 0.52, 0.44), 'rust_metal', uv=0.3)
    prim('cube', "C_LockPlate", (0, -0.26, 0.34), (0.1, 0.02, 0.12), 'brass', uv=0.2)
    parts["chest_body"] = join_group("chest_body")
    set_origin((0, 0.25, 0.42))
    begin()
    prim('cube', "C_Lid", (0, 0.0, 0.46), (0.92, 0.52, 0.08), 'wood_worn')
    prim('cyl', "C_LidTop", (0, 0.0, 0.5), (0.5, 0.92, 0.5), 'wood_worn', rot=(0, 1.5708, 0), seg=10)
    for s in (1, -1):
        prim('cube', "C_LidBand", (0.3 * s, 0, 0.49), (0.07, 0.54, 0.14), 'rust_metal', uv=0.3)
    parts["chest_lid"] = join_group("chest_lid")
    set_origin((0, 0, 0))
    return parts


def furn_safe():
    parts = {}
    begin()
    prim('cube', "S_Body", (0, 0, 0.35), (0.6, 0.5, 0.7), 'safe_paint')
    for s in (1, -1):
        prim('cube', "S_Foot", (0.25 * s, 0, 0.02), (0.08, 0.4, 0.04), 'steel', uv=0.2)
    parts["safe_body"] = join_group("safe_body")
    set_origin((-0.27, -0.25, 0))
    begin()
    prim('cube', "S_Door", (0.0, -0.27, 0.35), (0.54, 0.04, 0.62), 'safe_paint')
    prim('cyl', "S_Dial", (0.0, -0.3, 0.42), (0.12, 0.12, 0.03), 'brass', rot=(1.5708, 0, 0), seg=16, uv=0.2)
    prim('cube', "S_Lever", (0.0, -0.32, 0.42), (0.02, 0.02, 0.14), 'steel', uv=0.1)
    prim('cube', "S_Keyhole", (0.0, -0.3, 0.2), (0.03, 0.01, 0.05), 'black', uv=0.1)
    prim('cube', "S_Hinge", (-0.27, -0.27, 0.35), (0.04, 0.05, 0.5), 'steel', uv=0.2)
    parts["safe_door"] = join_group("safe_door")
    set_origin((0, 0, 0))
    return parts


def furn_front_door():
    """Вхідні двері 1.6 x 2.2 м із 5 замками. Лицьова сторона = -Y."""
    parts = {}
    begin()
    for s in (1, -1):
        prim('cube', "FD_Post", (0.85 * s, 0, 1.175), (0.15, 0.22, 2.35), 'wood_dark')
    prim('cube', "FD_Lintel", (0, 0, 2.275), (1.85, 0.22, 0.15), 'wood_dark')
    parts["frontdoor_frame"] = join_group("frontdoor_frame")

    set_origin((-0.78, 0, 0))
    begin()
    prim('cube', "FD_Leaf", (0, 0, 1.1), (1.56, 0.08, 2.18), 'wood_dark')
    for i, x in enumerate((-0.57, -0.19, 0.19, 0.57)):
        prim('cube', "FD_Plank%d" % i, (x, -0.05, 1.1), (0.36, 0.02, 2.1), 'wood_worn')
    for z in (0.35, 1.1, 1.85):
        prim('cube', "FD_Band", (0, -0.065, z), (1.5, 0.012, 0.09), 'rust_metal', uv=0.3)
    torus("FD_Handle", (0.62, -0.1, 0.95), 0.05, 0.01, 'brass', rot=(1.5708, 0, 0), seg=12, uv=0.1)
    parts["frontdoor_leaf"] = join_group("frontdoor_leaf")

    # 1) прибиті дошки
    set_origin((0, -0.075, 1.1))
    begin()
    for z, ang in ((0.62, 0.28), (1.1, -0.22), (1.58, 0.18)):
        prim('cube', "FD_Board", (0, -0.085, z), (1.9, 0.035, 0.2), 'wood_worn', rot=(0, ang, 0), uv=0.4)
        for nx in (-0.55, 0.0, 0.55):
            prim('cone', "FD_Nail", (nx, -0.115, z + nx * math.tan(ang) * 0.0), (0.02, 0.02, 0.03), 'rust_metal',
                 rot=(1.5708, 0, 0), seg=5, uv=0.1)
    parts["frontdoor_lock_boards"] = join_group("frontdoor_lock_boards")

    # 2) навісний замок (колодка)
    set_origin((0.45, -0.09, 0.55))
    begin()
    prim('cube', "PL_Hasp", (0.45, -0.075, 0.6), (0.1, 0.01, 0.2), 'steel', uv=0.2)
    prim('cube', "PL_Body", (0.45, -0.105, 0.47), (0.11, 0.05, 0.12), 'brass', uv=0.2)
    torus("PL_Shackle", (0.45, -0.105, 0.56), 0.035, 0.007, 'steel', rot=(0, 0, 0), seg=12, uv=0.1)
    prim('cyl', "PL_Key", (0.45, -0.132, 0.45), (0.02, 0.02, 0.01), 'black', rot=(1.5708, 0, 0), seg=8, uv=0.1)
    parts["frontdoor_lock_padlock"] = join_group("frontdoor_lock_padlock")

    # 3) кодовий замок
    set_origin((-0.45, -0.09, 1.4))
    begin()
    prim('cube', "CL_Box", (-0.45, -0.095, 1.4), (0.22, 0.05, 0.32), 'steel', uv=0.2)
    prim('cube', "CL_Display", (-0.45, -0.123, 1.5), (0.15, 0.008, 0.05), 'rubber_blue', uv=0.1)
    for r in range(4):
        for c in range(3):
            prim('cube', "CL_Key", (-0.45 + (c - 1) * 0.055, -0.125, 1.42 - r * 0.052 + 0.0),
                 (0.038, 0.01, 0.038), 'black', uv=0.1)
    parts["frontdoor_lock_code"] = join_group("frontdoor_lock_code")

    # 4) електричні дроти
    set_origin((0, -0.07, 2.0))
    begin()
    prim('cube', "EW_Box", (0, -0.09, 2.0), (0.2, 0.06, 0.14), 'rust_metal', uv=0.2)
    colors = ['rubber_red', 'rubber_blue', 'rubber_yellow']
    for i, col in enumerate(colors):
        z = 1.94 + 0.05 * i
        pts = [(-0.8, -0.09, z + 0.06), (-0.4, -0.11, z - 0.03), (0.0, -0.1, z), (0.4, -0.11, z + 0.03), (0.8, -0.09, z - 0.06)]
        for k in range(4):
            between("EW_%d_%d" % (i, k), pts[k], pts[k + 1], 0.009, col, seg=5, uv=0.1)
    parts["frontdoor_lock_wires"] = join_group("frontdoor_lock_wires")

    # 5) замочна щілина
    set_origin((0.55, -0.08, 1.1))
    begin()
    prim('cube', "KH_Lock", (0.55, -0.08, 1.15), (0.16, 0.035, 0.24), 'steel', uv=0.2)
    prim('cube', "KH_Plate", (0.55, -0.1, 1.15), (0.1, 0.012, 0.2), 'brass', uv=0.1)
    prim('cyl', "KH_Hole", (0.55, -0.108, 1.18), (0.03, 0.03, 0.01), 'black', rot=(1.5708, 0, 0), seg=10, uv=0.1)
    prim('cube', "KH_Slot", (0.55, -0.108, 1.11), (0.012, 0.01, 0.07), 'black', uv=0.1)
    parts["frontdoor_lock_keyhole"] = join_group("frontdoor_lock_keyhole")
    set_origin((0, 0, 0))
    return parts


def build_furniture():
    pieces = [furn_bed(), furn_wardrobe(), furn_chest(), furn_safe(), furn_front_door()]
    all_objs = []
    for idx, parts in enumerate(pieces):
        export_individual(parts)
        for o in parts.values():
            o.location.x += idx * 3.5
            all_objs.append(o)
    export_glb(all_objs, "furniture")


# ===========================================================================
#  ВЕЛИКІ ПРЕДМЕТИ ІНТЕР'ЄРУ (реквізит): замість "кубів" — впізнавані моделі
#  Система координат та сама, що й у меблів: origin = центр основи, лице = -Y,
#  габарити відповідають Furniture.Size у HouseMap.cs (X ширина, Y глибина, Z висота).
# ===========================================================================
def bx(name, c, s, mat, rot=(0, 0, 0), uv=0.5):
    return prim('cube', name, c, s, mat, rot=rot, uv=uv)


def cz(name, c, dia, h, mat, seg=12, rot=(0, 0, 0), uv=0.4):
    return prim('cyl', name, c, (dia, dia, h), mat, rot=rot, seg=seg, uv=uv)


def sp(name, c, s, mat, seg=10, uv=0.3):
    return prim('sphere', name, c, s, mat, seg=seg, smooth=True, uv=uv)


def one(name):
    return {name: join_group(name)}


def prop_nightstand():
    begin()
    for sx in (1, -1):
        for sy in (1, -1):
            bx("NS_Leg", (0.2 * sx, 0.17 * sy, 0.1), (0.045, 0.045, 0.2), 'wood_dark', uv=0.2)
    bx("NS_Body", (0, 0, 0.37), (0.46, 0.40, 0.34), 'wood_worn')
    bx("NS_Top", (0, 0, 0.585), (0.50, 0.45, 0.03), 'wood_dark')
    bx("NS_Drawer1", (0, -0.205, 0.44), (0.38, 0.02, 0.14), 'wood_dark', uv=0.3)
    bx("NS_Drawer2", (0, -0.205, 0.28), (0.38, 0.02, 0.12), 'wood_dark', uv=0.3)
    sp("NS_Knob1", (0, -0.225, 0.44), (0.04, 0.04, 0.04), 'brass', 8, 0.1)
    sp("NS_Knob2", (0, -0.225, 0.28), (0.04, 0.04, 0.04), 'brass', 8, 0.1)
    return one("prop_nightstand")


def prop_sink():
    begin()
    cz("SK_Pedestal", (0, 0.03, 0.36), 0.2, 0.72, 'ceramic', 14, uv=0.4)
    bx("SK_Basin", (0, 0, 0.8), (0.6, 0.5, 0.14), 'ceramic')
    bx("SK_Water", (0, -0.01, 0.872), (0.46, 0.36, 0.02), 'plaster_dirty', uv=0.4)
    bx("SK_Back", (0, 0.235, 0.98), (0.6, 0.03, 0.2), 'ceramic')
    cz("SK_TapBase", (0, 0.17, 0.92), 0.035, 0.1, 'steel', 8, uv=0.1)
    between("SK_Spout", (0, 0.17, 0.97), (0, 0.04, 0.96), 0.012, 'steel', seg=6, uv=0.1)
    for sx in (1, -1):
        sp("SK_Knob", (0.11 * sx, 0.19, 0.9), (0.045, 0.045, 0.045), 'brass', 8, 0.1)
    return one("prop_sink")


def prop_shelf_bath():
    """Відкритий стелаж 0.3 x 1.0 x 1.4; дошка на висоті 1.0 м — для предмета."""
    begin()
    for sx in (1, -1):
        for sy in (1, -1):
            bx("SB_Post", (0.135 * sx, 0.47 * sy, 0.7), (0.04, 0.05, 1.4), 'wood_dark', uv=0.3)
    for z in (0.06, 0.4, 0.7, 1.0, 1.385):
        bx("SB_Board", (0, 0, z), (0.30, 1.0, 0.03), 'wood_worn', uv=0.4)
    for y, z, h in ((0.33, 0.4, 0.2), (-0.33, 0.4, 0.16), (0.36, 0.7, 0.22)):
        cz("SB_Bottle", (0.02, y, z + 0.015 + h / 2), 0.06, h, 'glass', 8, uv=0.1)
        cz("SB_Cap", (0.02, y, z + 0.015 + h + 0.01), 0.04, 0.02, 'brass', 8, uv=0.1)
    bx("SB_Towel", (0, -0.3, 0.7 + 0.04), (0.2, 0.22, 0.06), 'cloth_gown', uv=0.2)
    bx("SB_Soap", (0.0, 0.33, 1.0 + 0.03), (0.08, 0.05, 0.04), 'cloth_plush_light', uv=0.1)
    return one("prop_shelf_bath")


def prop_shelf_side():
    """Дерев'яний стелаж з книжками 0.4 x 2.0 x 1.8; середина дошки на 0.9 м вільна."""
    begin()
    for sx in (1, -1):
        for sy in (1, -1):
            bx("SS_Post", (0.18 * sx, 0.97 * sy, 0.9), (0.05, 0.05, 1.8), 'wood_dark', uv=0.3)
    for z in (0.04, 0.45, 0.9, 1.35, 1.785):
        bx("SS_Board", (0, 0, z), (0.40, 2.0, 0.03), 'wood_worn', uv=0.4)
    rnd = random.Random(7)
    mats = ['rubber_red', 'rubber_blue', 'rubber_yellow', 'cloth_blanket', 'wood_dark', 'cloth_plush', 'cloth_gown']
    for z in (0.45, 1.35, 1.785):
        for lo, hi in ((-0.93, -0.35), (0.35, 0.93)):
            y = lo
            while y < hi - 0.05:
                t = rnd.uniform(0.03, 0.06)
                h = rnd.uniform(0.2, 0.3)
                bx("SS_Book", (0, y + t / 2, z + 0.015 + h / 2), (0.2, t, h), rnd.choice(mats), uv=0.15)
                y += t + 0.004
    return one("prop_shelf_side")


def prop_bathtub():
    begin()
    bx("BT_Body", (0, 0, 0.33), (0.8, 1.1, 0.5), 'ceramic')
    for sy in (1, -1):
        cz("BT_End", (0, 0.55 * sy, 0.33), 0.8, 0.5, 'ceramic', 20, uv=0.5)
    bx("BT_Floor", (0, 0, 0.60), (0.62, 1.1, 0.02), 'glass', uv=0.4)      # темна застояна вода
    for sy in (1, -1):
        sp("BT_FloorEnd", (0, 0.55 * sy, 0.60), (0.62, 0.62, 0.02), 'glass', 16, 0.4)
    for sx in (1, -1):
        for sy in (1, -1):
            between("BT_Foot", (0.28 * sx, 0.68 * sy, 0.1), (0.3 * sx, 0.72 * sy, 0.0), 0.05, 'brass', r1=0.035, seg=8, uv=0.2)
            sp("BT_FootBall", (0.28 * sx, 0.68 * sy, 0.1), (0.09, 0.09, 0.09), 'brass', 8, 0.2)
    cz("BT_TapBase", (0, 0.85, 0.7), 0.04, 0.16, 'steel', 8, uv=0.1)
    between("BT_Spout", (0, 0.85, 0.77), (0, 0.7, 0.74), 0.014, 'steel', seg=6, uv=0.1)
    for sx in (1, -1):
        sp("BT_Knob", (0.07 * sx, 0.87, 0.65), (0.04, 0.04, 0.04), 'brass', 8, 0.1)
    return one("prop_bathtub")


def prop_crib():
    begin()
    for sx in (1, -1):
        for sy in (1, -1):
            bx("CR_Post", (0.32 * sx, 0.62 * sy, 0.45), (0.05, 0.05, 0.9), 'wood_worn', uv=0.3)
    bx("CR_Base", (0, 0, 0.3), (0.62, 1.22, 0.03), 'wood_dark')
    bx("CR_Mattress", (0, 0, 0.355), (0.60, 1.18, 0.08), 'cloth_mattress', uv=0.3)
    bx("CR_Blanket", (0, -0.25, 0.405), (0.60, 0.62, 0.025), 'cloth_blanket', uv=0.3)
    for sy in (1, -1):
        bx("CR_Board", (0, 0.62 * sy, 0.58), (0.64, 0.04, 0.5), 'wood_worn', uv=0.4)
        bx("CR_BoardTop", (0, 0.62 * sy, 0.86), (0.66, 0.05, 0.04), 'wood_dark', uv=0.3)
    for sx in (1, -1):
        bx("CR_RailTop", (0.32 * sx, 0, 0.86), (0.04, 1.24, 0.04), 'wood_dark', uv=0.3)
        bx("CR_RailLow", (0.32 * sx, 0, 0.36), (0.03, 1.2, 0.03), 'wood_dark', uv=0.3)
        for i in range(9):
            bx("CR_Bar", (0.32 * sx, -0.5 + i * 0.125, 0.61), (0.018, 0.018, 0.5), 'wood_worn', uv=0.15)
    return one("prop_crib")


def prop_fireplace():
    begin()
    for sx in (1, -1):
        bx("FP_Pillar", (0.6 * sx, 0, 0.5), (0.4, 0.6, 1.0), 'stone_wall', uv=1.0)
    bx("FP_Lintel", (0, 0, 1.06), (1.6, 0.6, 0.12), 'stone_wall', uv=1.0)
    bx("FP_Top", (0, 0, 1.22), (1.5, 0.52, 0.2), 'stone_wall', uv=1.0)
    bx("FP_Mantel", (0, -0.02, 1.36), (1.64, 0.66, 0.08), 'wood_dark', uv=0.5)
    bx("FP_Back", (0, 0.26, 0.5), (0.8, 0.04, 1.0), 'black', uv=0.5)
    bx("FP_Hearth", (0, -0.02, 0.02), (0.8, 0.56, 0.04), 'black', uv=0.5)
    bx("FP_HearthStone", (0, -0.36, 0.02), (1.5, 0.14, 0.04), 'stone_wall', uv=1.0)
    for sx in (1, -1):
        bx("FP_Andiron", (0.28 * sx, -0.1, 0.1), (0.04, 0.3, 0.12), 'steel', uv=0.2)
    cz("FP_Log1", (0, 0.0, 0.11), 0.1, 0.56, 'wood_dark', 8, rot=(0, 1.5708, 0), uv=0.3)
    cz("FP_Log2", (0.05, -0.12, 0.13), 0.09, 0.5, 'wood_dark', 8, rot=(0, 1.5708, 0.4), uv=0.3)
    cz("FP_Log3", (-0.05, 0.1, 0.12), 0.09, 0.5, 'wood_worn', 8, rot=(0, 1.5708, -0.3), uv=0.3)
    bx("FP_Ash", (0, 0, 0.045), (0.6, 0.4, 0.015), 'plaster_dirty', uv=0.3)
    cz("FP_Candle", (-0.55, 0, 1.4 + 0.07), 0.04, 0.14, 'ivory', 8, uv=0.1)
    cz("FP_CandleBase", (-0.55, 0, 1.4 + 0.01), 0.09, 0.02, 'brass', 10, uv=0.1)
    return one("prop_fireplace")


def prop_piano():
    begin()
    bx("PI_Body", (0, 0.1, 0.62), (1.5, 0.4, 1.1), 'piano_black', uv=0.6)
    bx("PI_Lid", (0, 0.08, 1.19), (1.52, 0.44, 0.04), 'piano_black', uv=0.6)
    bx("PI_Keybed", (0, -0.17, 0.7), (1.44, 0.28, 0.06), 'piano_black', uv=0.6)
    bx("PI_Keys", (0, -0.2, 0.745), (1.36, 0.2, 0.03), 'ivory', uv=0.3)
    for i in range(36):
        if (i % 7) in (2, 6):
            continue
        bx("PI_Black", (-0.66 + i * 0.0375, -0.15, 0.775), (0.02, 0.11, 0.025), 'black', uv=0.1)
    for i in range(37):
        bx("PI_Gap", (-0.68 + i * 0.0378, -0.298, 0.745), (0.002, 0.004, 0.03), 'black', uv=0.1)
    bx("PI_Fall", (0, -0.03, 0.82), (1.4, 0.02, 0.12), 'piano_black', uv=0.5)
    bx("PI_Stand", (0, -0.04, 0.98), (0.9, 0.02, 0.22), 'wood_worn', rot=(0.2, 0, 0), uv=0.4)
    bx("PI_Panel", (0, -0.103, 0.45), (1.2, 0.01, 0.35), 'wood_dark', uv=0.5)
    for sx in (1, -1):
        bx("PI_Leg", (0.68 * sx, -0.14, 0.33), (0.1, 0.1, 0.66), 'piano_black', uv=0.4)
        bx("PI_LegBack", (0.68 * sx, 0.2, 0.33), (0.1, 0.1, 0.66), 'piano_black', uv=0.4)
    for sx in (-1, 0, 1):
        bx("PI_Pedal", (0.12 * sx, -0.19, 0.08), (0.06, 0.1, 0.02), 'brass', uv=0.1)
    for sx in (1, -1):
        cz("PI_Candle", (0.6 * sx, 0.05, 1.21 + 0.06), 0.03, 0.12, 'ivory', 8, uv=0.1)
        cz("PI_CandleBase", (0.6 * sx, 0.05, 1.215), 0.08, 0.02, 'brass', 10, uv=0.1)
    return one("prop_piano")


def prop_sofa():
    begin()
    for sx in (1, -1):
        for sy in (1, -1):
            cz("SO_Foot", (0.9 * sx, 0.38 * sy, 0.06), 0.07, 0.12, 'wood_dark', 8, uv=0.2)
    bx("SO_Base", (0, 0, 0.24), (1.96, 0.86, 0.24), 'cloth_sofa', uv=0.5)
    for i, x in enumerate((-0.62, 0.0, 0.62)):
        bx("SO_Seat", (x, -0.05, 0.45), (0.6, 0.66, 0.16), 'cloth_sofa', uv=0.4)
    bx("SO_Back", (0, 0.36, 0.58), (1.96, 0.2, 0.5), 'cloth_sofa', uv=0.5)
    for i, x in enumerate((-0.62, 0.0, 0.62)):
        bx("SO_BackCushion", (x, 0.2, 0.62), (0.58, 0.14, 0.34), 'cloth_sofa', rot=(-0.2, 0, 0), uv=0.4)
    for sx in (1, -1):
        bx("SO_Arm", (0.9 * sx, 0, 0.43), (0.2, 0.88, 0.5), 'cloth_sofa', uv=0.5)
        sp("SO_ArmTop", (0.9 * sx, 0, 0.68), (0.2, 0.88, 0.12), 'cloth_sofa', 10, 0.5)
    bx("SO_Throw", (-0.35, -0.1, 0.545), (0.5, 0.3, 0.02), 'cloth_blanket', rot=(0, 0, 0.3), uv=0.3)
    return one("prop_sofa")


def prop_table():
    begin()
    bx("TB_Top", (0, 0, 0.77), (1.1, 2.8, 0.06), 'wood_worn', uv=0.6)
    bx("TB_Apron1", (0, 1.25, 0.7), (0.9, 0.04, 0.1), 'wood_dark', uv=0.4)
    bx("TB_Apron2", (0, -1.25, 0.7), (0.9, 0.04, 0.1), 'wood_dark', uv=0.4)
    for sx in (1, -1):
        bx("TB_ApronSide", (0.43 * sx, 0, 0.7), (0.04, 2.5, 0.1), 'wood_dark', uv=0.4)
        for sy in (1, -1):
            bx("TB_Leg", (0.45 * sx, 1.25 * sy, 0.37), (0.09, 0.09, 0.74), 'wood_dark', uv=0.3)
    bx("TB_Runner", (0, 0, 0.802), (0.5, 2.2, 0.006), 'cloth_blanket', uv=0.4)
    for sy in (1, -1):
        cz("TB_CandleBase", (0, 1.2 * sy, 0.83), 0.09, 0.04, 'brass', 10, uv=0.1)
        cz("TB_CandleStem", (0, 1.2 * sy, 0.92), 0.025, 0.2, 'brass', 8, uv=0.1)
        cz("TB_Candle", (0, 1.2 * sy, 1.06), 0.035, 0.12, 'ivory', 8, uv=0.1)
    return one("prop_table")


def prop_counter():
    begin()
    bx("CT_Carcass", (0, 0, 0.42), (2.96, 0.56, 0.8), 'wood_worn', uv=0.6)
    bx("CT_Kick", (0, -0.02, 0.04), (2.9, 0.5, 0.08), 'black', uv=0.4)
    for i in range(6):
        x = -1.25 + i * 0.5
        bx("CT_Door", (x, -0.285, 0.44), (0.46, 0.02, 0.68), 'wood_dark', uv=0.4)
        bx("CT_DoorPanel", (x, -0.298, 0.44), (0.34, 0.008, 0.52), 'wood_worn', uv=0.3)
        sp("CT_Knob", (x + 0.17 * (1 if i % 2 == 0 else -1), -0.31, 0.62), (0.035, 0.035, 0.035), 'brass', 8, 0.1)
    bx("CT_Top", (0, -0.01, 0.88), (3.04, 0.62, 0.04), 'wood_dark', uv=0.6)
    bx("CT_SinkRim", (-0.4, 0.0, 0.905), (0.5, 0.4, 0.012), 'steel', uv=0.3)
    bx("CT_SinkBowl", (-0.4, 0.0, 0.912), (0.44, 0.34, 0.004), 'black', uv=0.3)
    cz("CT_TapBase", (-0.4, 0.23, 0.97), 0.035, 0.12, 'steel', 8, uv=0.1)
    between("CT_Spout", (-0.4, 0.23, 1.03), (-0.4, 0.1, 1.0), 0.012, 'steel', seg=6, uv=0.1)
    bx("CT_Splash", (0, 0.295, 1.08), (3.0, 0.03, 0.3), 'tile_white', uv=0.5)
    cz("CT_Pot", (1.3, 0.1, 0.98), 0.26, 0.16, 'steel', 14, uv=0.3)
    cz("CT_PotLid", (1.3, 0.1, 1.07), 0.27, 0.02, 'steel', 14, uv=0.3)
    sp("CT_PotKnob", (1.3, 0.1, 1.1), (0.04, 0.04, 0.04), 'black', 8, 0.1)
    return one("prop_counter")


def prop_microwave():
    begin()
    bx("MW_Body", (0, 0, 0.15), (0.45, 0.35, 0.30), 'enamel_cream', uv=0.4)
    bx("MW_DoorFrame", (-0.06, -0.178, 0.15), (0.31, 0.012, 0.25), 'steel', uv=0.2)
    bx("MW_Glass", (-0.06, -0.186, 0.15), (0.26, 0.006, 0.2), 'glass', uv=0.2)
    bx("MW_Panel", (0.165, -0.178, 0.15), (0.09, 0.012, 0.25), 'black', uv=0.2)
    bx("MW_Display", (0.165, -0.186, 0.22), (0.06, 0.004, 0.03), 'rubber_blue', uv=0.1)
    for i in range(4):
        sp("MW_Button", (0.15 + (i % 2) * 0.03, -0.188, 0.15 - (i // 2) * 0.04), (0.02, 0.012, 0.02), 'steel', 6, 0.1)
    sp("MW_Dial", (0.165, -0.19, 0.06), (0.04, 0.03, 0.04), 'steel', 8, 0.1)
    bx("MW_Handle", (0.085, -0.19, 0.15), (0.012, 0.02, 0.18), 'steel', uv=0.1)
    for sx in (1, -1):
        for sy in (1, -1):
            bx("MW_Foot", (0.18 * sx, 0.12 * sy, 0.006), (0.04, 0.04, 0.012), 'black', uv=0.1)
    return one("prop_microwave")


def prop_fridge():
    begin()
    bx("FR_Body", (0, 0, 0.9), (0.70, 0.70, 1.80), 'enamel_cream', uv=0.6)
    bx("FR_Seam", (0, -0.352, 1.35), (0.68, 0.006, 0.014), 'black', uv=0.1)
    bx("FR_SeamLow", (0, -0.352, 0.08), (0.66, 0.006, 0.012), 'black', uv=0.1)
    bx("FR_DoorUp", (0, -0.356, 1.58), (0.66, 0.008, 0.4), 'enamel_cream', uv=0.5)
    bx("FR_DoorLow", (0, -0.356, 0.72), (0.66, 0.008, 1.2), 'enamel_cream', uv=0.5)
    bx("FR_HandleUp", (0.27, -0.385, 1.55), (0.025, 0.04, 0.26), 'steel', uv=0.2)
    bx("FR_HandleLow", (0.27, -0.385, 1.05), (0.025, 0.04, 0.5), 'steel', uv=0.2)
    bx("FR_Badge", (-0.2, -0.36, 1.62), (0.14, 0.006, 0.04), 'steel', uv=0.1)
    for sx in (1, -1):
        bx("FR_Foot", (0.3 * sx, -0.28, 0.02), (0.06, 0.06, 0.04), 'black', uv=0.1)
    bx("FR_Magnet", (-0.15, -0.362, 1.1), (0.08, 0.004, 0.08), 'rubber_red', uv=0.1)
    bx("FR_Note", (-0.15, -0.364, 1.0), (0.1, 0.002, 0.12), 'ivory', uv=0.1)
    return one("prop_fridge")


def prop_clock():
    begin()
    bx("GC_Base", (0, 0, 0.22), (0.40, 0.30, 0.44), 'wood_dark', uv=0.4)
    bx("GC_BaseTop", (0, 0, 0.455), (0.44, 0.33, 0.03), 'wood_worn', uv=0.3)
    bx("GC_Body", (0, 0, 0.98), (0.30, 0.24, 1.02), 'wood_dark', uv=0.4)
    bx("GC_Window", (0, -0.125, 1.0), (0.2, 0.006, 0.7), 'glass', uv=0.2)
    cz("GC_Pendulum", (0, -0.1, 0.78), 0.12, 0.012, 'brass', 14, rot=(1.5708, 0, 0), uv=0.1)
    bx("GC_Rod", (0, -0.1, 1.05), (0.01, 0.006, 0.5), 'brass', uv=0.1)
    bx("GC_Head", (0, 0, 1.68), (0.40, 0.30, 0.38), 'wood_dark', uv=0.4)
    cz("GC_Face", (0, -0.152, 1.68), 0.28, 0.012, 'ivory', 20, rot=(1.5708, 0, 0), uv=0.3)
    for i in range(12):
        a = i * math.pi / 6
        bx("GC_Tick", (0.115 * math.sin(a), -0.16, 1.68 + 0.115 * math.cos(a)), (0.012, 0.004, 0.03), 'black', rot=(0, -a, 0), uv=0.05)
    bx("GC_HandH", (0.03, -0.162, 1.7), (0.012, 0.004, 0.08), 'black', rot=(0, 0.6, 0), uv=0.05)
    bx("GC_HandM", (-0.02, -0.164, 1.74), (0.01, 0.004, 0.11), 'black', rot=(0, -0.3, 0), uv=0.05)
    bx("GC_Crown", (0, 0, 1.895), (0.44, 0.32, 0.04), 'wood_worn', uv=0.3)
    prim('cone', "GC_Pediment", (0, 0, 1.935), (0.4, 0.3, 0.05), 'wood_dark', seg=4, r2=0.5, rot=(0, 0, 0.7854), uv=0.3)
    sp("GC_Finial", (0, 0, 1.98), (0.04, 0.04, 0.04), 'brass', 8, 0.1)
    return one("prop_clock")


def prop_furnace():
    begin()
    bx("FU_Base", (0, 0, 0.15), (1.2, 1.2, 0.3), 'stone_wall', uv=1.0)
    cz("FU_Tank", (0, 0.1, 0.98), 0.9, 1.35, 'rust_metal', 20, uv=0.8)
    cz("FU_TankCap", (0, 0.1, 1.68), 0.94, 0.05, 'rust_metal', 20, uv=0.8)
    for z in (0.5, 0.98, 1.45):
        cz("FU_Band", (0, 0.1, z), 0.93, 0.04, 'steel', 20, uv=0.3)
    bx("FU_Firebox", (0, -0.4, 0.6), (0.7, 0.4, 0.55), 'rust_metal', uv=0.5)
    bx("FU_Door", (0, -0.612, 0.62), (0.44, 0.03, 0.34), 'rust_metal', uv=0.3)
    bx("FU_DoorGlow", (0, -0.63, 0.62), (0.28, 0.006, 0.18), 'black', uv=0.2)
    bx("FU_AshDoor", (0, -0.612, 0.36), (0.4, 0.03, 0.12), 'rust_metal', uv=0.3)
    bx("FU_Handle", (0.2, -0.64, 0.62), (0.03, 0.04, 0.12), 'steel', uv=0.1)
    between("FU_Pipe1", (0.0, 0.1, 1.7), (0.0, 0.1, 1.8), 0.1, 'steel', seg=12, uv=0.3)
    between("FU_Pipe2", (0.0, 0.1, 1.78), (0.45, 0.1, 1.78), 0.07, 'rust_metal', seg=10, uv=0.3)
    between("FU_PipeSide", (0.4, 0.1, 0.5), (0.52, 0.1, 0.5), 0.05, 'steel', seg=8, uv=0.2)
    between("FU_PipeSideUp", (0.52, 0.1, 0.5), (0.52, 0.1, 1.2), 0.04, 'steel', seg=8, uv=0.2)
    cz("FU_Gauge", (-0.2, -0.33, 1.3), 0.16, 0.03, 'brass', 14, rot=(1.5708, 0, 0), uv=0.1)
    cz("FU_GaugeFace", (-0.2, -0.347, 1.3), 0.12, 0.006, 'ivory', 14, rot=(1.5708, 0, 0), uv=0.1)
    cz("FU_Valve", (0.52, 0.1, 1.2), 0.12, 0.02, 'steel', 12, uv=0.1)
    return one("prop_furnace")


def prop_car():
    begin()
    bx("CA_Body", (0, 0, 0.62), (1.8, 4.2, 0.5), 'car_paint', uv=1.0)
    bx("CA_Hood", (0, -1.45, 0.89), (1.6, 1.3, 0.06), 'car_paint', uv=1.0)
    bx("CA_Trunk", (0, 1.55, 0.89), (1.6, 1.0, 0.06), 'car_paint', uv=1.0)
    bx("CA_Cabin", (0, 0.1, 1.12), (1.56, 1.8, 0.5), 'car_paint', uv=1.0)
    bx("CA_Roof", (0, 0.1, 1.38), (1.58, 1.84, 0.05), 'car_paint', uv=1.0)
    for sx in (1, -1):
        bx("CA_WinSide", (0.79 * sx, 0.1, 1.13), (0.02, 1.5, 0.34), 'glass', uv=0.5)
        bx("CA_Door", (0.905 * sx, 0.1, 0.62), (0.01, 0.01, 0.46), 'black', uv=0.2)
        bx("CA_DoorLine", (0.905 * sx, -0.5, 0.62), (0.01, 0.012, 0.46), 'black', uv=0.2)
        bx("CA_DoorLine2", (0.905 * sx, 0.75, 0.62), (0.01, 0.012, 0.46), 'black', uv=0.2)
        bx("CA_Handle", (0.91 * sx, 0.5, 0.78), (0.015, 0.14, 0.025), 'steel', uv=0.1)
    bx("CA_Windshield", (0, -0.88, 1.12), (1.4, 0.03, 0.38), 'glass', rot=(-0.3, 0, 0), uv=0.5)
    bx("CA_RearGlass", (0, 1.07, 1.12), (1.4, 0.03, 0.34), 'glass', rot=(0.3, 0, 0), uv=0.5)
    for sx in (1, -1):
        for sy in (1, -1):
            bx("CA_Pillar", (0.78 * sx, (0.1 + 0.92 * sy), 1.12), (0.06, 0.06, 0.5), 'car_paint', uv=0.3)
    bx("CA_BumperF", (0, -2.07, 0.45), (1.9, 0.1, 0.12), 'steel', uv=0.3)
    bx("CA_BumperR", (0, 2.07, 0.45), (1.9, 0.1, 0.12), 'steel', uv=0.3)
    bx("CA_Grille", (0, -2.105, 0.68), (0.8, 0.02, 0.2), 'steel', uv=0.2)
    for i in range(5):
        bx("CA_GrilleBar", (-0.3 + i * 0.15, -2.115, 0.68), (0.02, 0.01, 0.18), 'black', uv=0.1)
    for sx in (1, -1):
        sp("CA_Headlight", (0.62 * sx, -2.08, 0.72), (0.22, 0.12, 0.22), 'ivory', 10, 0.2)
        bx("CA_Taillight", (0.7 * sx, 2.1, 0.72), (0.2, 0.02, 0.1), 'rubber_red', uv=0.2)
    bx("CA_Plate", (0, 2.105, 0.62), (0.3, 0.01, 0.1), 'ivory', uv=0.1)
    for sx in (1, -1):
        for sy in (1, -1):
            cz("CA_Tire", (0.86 * sx, 1.3 * sy, 0.32), 0.64, 0.22, 'black', 16, rot=(0, 1.5708, 0), uv=0.3)
            cz("CA_Rim", (0.9 * sx, 1.3 * sy, 0.32), 0.34, 0.2, 'steel', 12, rot=(0, 1.5708, 0), uv=0.2)
            cz("CA_Hub", (0.93 * sx, 1.3 * sy, 0.32), 0.1, 0.2, 'rust_metal', 8, rot=(0, 1.5708, 0), uv=0.1)
    bx("CA_Mirror", (0.95, -0.55, 0.98), (0.12, 0.06, 0.08), 'car_paint', uv=0.1)
    bx("CA_Mirror2", (-0.95, -0.55, 0.98), (0.12, 0.06, 0.08), 'car_paint', uv=0.1)
    return one("prop_car")


def prop_workbench():
    begin()
    bx("WB_Top", (0, 0, 0.87), (2.4, 0.7, 0.06), 'wood_worn', uv=0.6)
    for sx in (1, -1):
        for sy in (1, -1):
            bx("WB_Leg", (1.12 * sx, 0.28 * sy, 0.42), (0.09, 0.09, 0.84), 'wood_dark', uv=0.3)
    bx("WB_Shelf", (0, 0, 0.22), (2.3, 0.6, 0.03), 'wood_dark', uv=0.5)
    bx("WB_ApronF", (0, -0.3, 0.78), (2.2, 0.03, 0.12), 'wood_dark', uv=0.4)
    bx("WB_ApronB", (0, 0.3, 0.78), (2.2, 0.03, 0.12), 'wood_dark', uv=0.4)
    bx("WB_Peg", (0, 0.33, 1.3), (2.4, 0.03, 0.7), 'wood_worn', uv=0.6)
    # інструменти на стіні
    between("WB_Wrench", (-0.9, 0.3, 1.55), (-0.9, 0.3, 1.2), 0.014, 'steel', seg=6, uv=0.1)
    cz("WB_WrenchHead", (-0.9, 0.3, 1.58), 0.07, 0.016, 'steel', 8, rot=(1.5708, 0, 0), uv=0.1)
    bx("WB_Saw", (0.5, 0.3, 1.35), (0.5, 0.008, 0.1), 'steel', rot=(0, -0.15, 0), uv=0.3)
    bx("WB_SawHandle", (0.78, 0.3, 1.4), (0.1, 0.02, 0.12), 'wood_dark', uv=0.2)
    torus("WB_Rope", (-0.2, 0.3, 1.35), 0.12, 0.025, 'rope', rot=(1.5708, 0, 0), seg=14, uv=0.2)
    between("WB_Chisel", (0.1, 0.3, 1.2), (0.1, 0.3, 1.5), 0.01, 'steel', seg=6, uv=0.1)
    between("WB_Chisel2", (0.2, 0.3, 1.22), (0.2, 0.3, 1.5), 0.01, 'steel', seg=6, uv=0.1)
    # лещата
    bx("WB_ViceBase", (1.0, -0.1, 0.94), (0.16, 0.22, 0.1), 'rust_metal', uv=0.2)
    bx("WB_ViceJaw", (1.0, -0.2, 1.0), (0.16, 0.05, 0.08), 'steel', uv=0.2)
    between("WB_ViceScrew", (1.0, -0.2, 0.98), (1.0, -0.36, 0.98), 0.015, 'steel', seg=8, uv=0.1)
    between("WB_ViceBar", (0.94, -0.36, 0.98), (1.06, -0.36, 0.98), 0.012, 'steel', seg=6, uv=0.1)
    # дрібниці
    cz("WB_Can", (0.45, 0.12, 0.96), 0.1, 0.12, 'rust_metal', 10, uv=0.2)
    bx("WB_Nails", (0.7, 0.05, 0.92), (0.1, 0.07, 0.04), 'wood_dark', uv=0.1)
    cz("WB_OilCan", (-0.05, 0.15, 0.96), 0.08, 0.12, 'brass', 10, uv=0.1)
    bx("WB_Rag", (0.2, -0.15, 0.905), (0.22, 0.14, 0.008), 'cloth_blanket', uv=0.2)
    return one("prop_workbench")


def prop_sauna_bench():
    begin()
    for i in range(3):
        bx("SA_Low", (0, -0.25 + i * 0.1, 0.235), (1.6, 0.085, 0.03), 'wood_worn', uv=0.4)
    for i in range(4):
        bx("SA_Up", (0, 0.0 + i * 0.09, 0.475), (1.6, 0.08, 0.03), 'wood_worn', uv=0.4)
    for sx in (1, -1):
        bx("SA_PostUp", (0.75 * sx, 0.14, 0.23), (0.06, 0.3, 0.46), 'wood_dark', uv=0.3)
        bx("SA_PostLow", (0.75 * sx, -0.15, 0.11), (0.06, 0.3, 0.22), 'wood_dark', uv=0.3)
    bx("SA_Back", (0, 0.29, 0.72), (1.6, 0.03, 0.42), 'wood_worn', uv=0.4)
    cz("SA_Bucket", (0.6, -0.2, 0.35), 0.22, 0.2, 'wood_dark', 12, uv=0.2)
    cz("SA_BucketBand", (0.6, -0.2, 0.4), 0.225, 0.02, 'steel', 12, uv=0.1)
    between("SA_Ladle", (0.5, -0.2, 0.45), (0.3, -0.12, 0.3), 0.012, 'wood_worn', seg=6, uv=0.1)
    bx("SA_Towel", (-0.55, -0.2, 0.26), (0.4, 0.2, 0.02), 'cloth_gown', uv=0.2)
    return one("prop_sauna_bench")


def prop_crossbow_table():
    begin()
    bx("XT_Top", (0, 0, 0.775), (1.2, 0.7, 0.05), 'wood_dark', uv=0.5)
    for sx in (1, -1):
        for sy in (1, -1):
            bx("XT_Leg", (0.55 * sx, 0.3 * sy, 0.375), (0.08, 0.08, 0.75), 'wood_worn', uv=0.3)
    bx("XT_Rail", (0, 0.3, 0.2), (1.1, 0.04, 0.05), 'wood_worn', uv=0.3)
    bx("XT_Drawer", (0, -0.31, 0.68), (0.5, 0.02, 0.1), 'wood_worn', uv=0.3)
    sp("XT_Knob", (0, -0.33, 0.68), (0.035, 0.035, 0.035), 'brass', 8, 0.1)
    cz("XT_CandleBase", (-0.45, 0.2, 0.81), 0.08, 0.02, 'brass', 10, uv=0.1)
    cz("XT_Candle", (-0.45, 0.2, 0.88), 0.035, 0.12, 'ivory', 8, uv=0.1)
    bx("XT_Paper", (0.4, 0.05, 0.803), (0.25, 0.18, 0.004), 'ivory', rot=(0, 0, 0.3), uv=0.2)
    bx("XT_Paper2", (0.38, 0.0, 0.808), (0.22, 0.16, 0.004), 'ivory', rot=(0, 0, -0.2), uv=0.2)
    return one("prop_crossbow_table")


def prop_guillotine():
    begin()
    bx("GU_Platform", (0, 0, 0.27), (1.0, 1.3, 0.54), 'wood_dark', uv=0.6)
    bx("GU_Plank", (0, -0.12, 0.57), (0.56, 1.2, 0.06), 'wood_worn', uv=0.5)
    for sx in (1, -1):
        bx("GU_Upright", (0.4 * sx, 0.0, 1.5), (0.12, 0.16, 1.9), 'wood_dark', uv=0.4)
        bx("GU_Groove", (0.335 * sx, 0.0, 1.5), (0.02, 0.06, 1.9), 'black', uv=0.2)
        bx("GU_Brace", (0.4 * sx, 0.0, 0.62), (0.16, 0.22, 0.1), 'wood_worn', uv=0.3)
    bx("GU_Beam", (0, 0, 2.34), (1.0, 0.18, 0.12), 'wood_dark', uv=0.4)
    bx("GU_Weight", (0, 0, 2.02), (0.5, 0.12, 0.16), 'rust_metal', uv=0.3)
    bx("GU_Blade", (0, 0, 1.78), (0.56, 0.03, 0.34), 'steel', rot=(0, 0.25, 0), uv=0.3)
    bx("GU_BladeBack", (0, 0, 1.97), (0.56, 0.035, 0.04), 'rust_metal', uv=0.2)
    between("GU_Rope", (0, 0, 2.28), (0, 0, 2.1), 0.02, 'rope', seg=8, uv=0.1)
    bx("GU_StockLow", (0, -0.12, 0.65), (0.62, 0.08, 0.12), 'wood_worn', uv=0.3)
    bx("GU_StockHigh", (0, -0.12, 0.89), (0.62, 0.08, 0.12), 'wood_worn', uv=0.3)
    for sx in (1, -1):
        bx("GU_StockPost", (0.29 * sx, -0.12, 0.77), (0.05, 0.08, 0.2), 'wood_worn', uv=0.3)
    bx("GU_Basket", (0, 0.5, 0.74), (0.5, 0.36, 0.3), 'wood_worn', uv=0.3)
    bx("GU_BasketInner", (0, 0.5, 0.885), (0.42, 0.28, 0.01), 'cloth_blanket', uv=0.2)
    bx("GU_Stain", (0, -0.02, 0.605), (0.3, 0.4, 0.004), 'cloth_blanket', uv=0.2)
    return one("prop_guillotine")


def prop_raven_cage():
    begin()
    cz("RC_Column", (0, 0, 0.25), 0.3, 0.5, 'wood_dark', 12, uv=0.3)
    cz("RC_Top", (0, 0, 0.525), 0.9, 0.05, 'wood_dark', 18, uv=0.5)
    cz("RC_Foot", (0, 0, 0.03), 0.6, 0.06, 'wood_dark', 14, uv=0.4)
    n = 16
    for i in range(n):
        a = i * 2 * math.pi / n
        cz("RC_Bar", (0.4 * math.cos(a), 0.4 * math.sin(a), 0.94), 0.02, 0.78, 'steel', 6, uv=0.1)
    torus("RC_RingLow", (0, 0, 0.56), 0.4, 0.014, 'steel', seg=20, uv=0.2)
    torus("RC_RingMid", (0, 0, 0.95), 0.4, 0.012, 'steel', seg=20, uv=0.2)
    torus("RC_RingTop", (0, 0, 1.33), 0.4, 0.014, 'steel', seg=20, uv=0.2)
    prim('cone', "RC_Dome", (0, 0, 1.45), (0.88, 0.88, 0.24), 'brass', seg=16, r2=0.0, uv=0.4)
    torus("RC_Handle", (0, 0, 1.59), 0.05, 0.012, 'brass', rot=(1.5708, 0, 0), seg=10, uv=0.1)
    bx("RC_Latch", (0, -0.41, 0.95), (0.06, 0.02, 0.08), 'brass', uv=0.1)
    cz("RC_Perch", (0, 0, 0.88), 0.03, 0.74, 'wood_worn', 8, rot=(0, 1.5708, 0), uv=0.1)
    # крук
    sp("RC_Body", (0, 0.02, 1.0), (0.2, 0.34, 0.2), 'feathers', 12, 0.2)
    sp("RC_Head", (0, -0.15, 1.1), (0.13, 0.13, 0.13), 'feathers', 10, 0.2)
    between("RC_Beak", (0, -0.2, 1.09), (0, -0.33, 1.07), 0.032, 'steel', r1=0.003, seg=6, uv=0.1)
    for sx in (1, -1):
        sp("RC_Eye", (0.05 * sx, -0.2, 1.13), (0.025, 0.025, 0.025), 'ivory', 6, 0.05)
        sp("RC_Wing", (0.1 * sx, 0.06, 1.0), (0.06, 0.28, 0.17), 'feathers', 8, 0.2)
        between("RC_Foot", (0.03 * sx, 0.0, 0.93), (0.03 * sx, 0.0, 0.89), 0.01, 'steel', seg=5, uv=0.05)
    bx("RC_Tail", (0, 0.26, 0.97), (0.11, 0.24, 0.02), 'feathers', rot=(-0.35, 0, 0), uv=0.1)
    return one("prop_raven_cage")


def prop_crate():
    begin()
    for sx in (1, -1):
        for sy in (1, -1):
            bx("CR_Post", (0.455 * sx, 0.455 * sy, 0.5), (0.09, 0.09, 1.0), 'wood_dark', uv=0.3)
    for k in range(4):
        z = 0.12 + k * 0.255
        for sx in (1, -1):
            bx("CR_PlankX", (0.485 * sx, 0, z), (0.03, 0.82, 0.2), 'wood_worn', uv=0.4)
        for sy in (1, -1):
            bx("CR_PlankY", (0, 0.485 * sy, z), (0.82, 0.03, 0.2), 'wood_worn', uv=0.4)
    for i in range(5):
        bx("CR_TopPlank", (-0.4 + i * 0.2, 0, 0.985), (0.19, 0.98, 0.03), 'wood_worn', uv=0.4)
    for sx in (1, -1):
        between("CR_BraceX", (0.5 * sx, -0.38, 0.12), (0.5 * sx, 0.38, 0.88), 0.03, 'wood_dark', seg=4, uv=0.2)
    for sy in (1, -1):
        between("CR_BraceY", (-0.38, 0.5 * sy, 0.12), (0.38, 0.5 * sy, 0.88), 0.03, 'wood_dark', seg=4, uv=0.2)
    return one("prop_crate")


def prop_well():
    begin()
    n = 16
    for row, (z, off) in enumerate(((0.2, 0.0), (0.6, 0.5))):
        for i in range(n):
            a = (i + off) * 2 * math.pi / n
            bx("WL_Stone", (0.77 * math.cos(a), 0.77 * math.sin(a), z), (0.32, 0.3, 0.4), 'stone_wall',
               rot=(0, 0, a + math.pi / 2), uv=0.6)
    cz("WL_Dark", (0, 0, 0.05), 1.3, 0.02, 'black', 20, uv=0.5)
    cz("WL_Water", (0, 0, 0.3), 1.3, 0.02, 'glass', 20, uv=0.5)
    for sx in (1, -1):
        bx("WL_Post", (0.72 * sx, 0.45, 1.3), (0.09, 0.09, 1.8), 'wood_dark', uv=0.3)
        between("WL_Strut", (0.72 * sx, 0.45, 1.1), (0.72 * sx, 0.9, 0.78), 0.03, 'wood_worn', seg=5, uv=0.2)
    bx("WL_Roof1", (0, 0.45, 2.3), (1.9, 0.6, 0.04), 'wood_worn', rot=(0.5, 0, 0), uv=0.4)
    bx("WL_Roof2", (0, 0.0, 2.15), (1.9, 0.6, 0.04), 'wood_worn', rot=(-0.5, 0, 0), uv=0.4)
    bx("WL_Ridge", (0, 0.22, 2.4), (1.9, 0.08, 0.06), 'wood_dark', uv=0.3)
    cz("WL_Drum", (0, 0.45, 1.2), 0.14, 1.34, 'wood_worn', 10, rot=(0, 1.5708, 0), uv=0.2)
    cz("WL_Rope", (0, 0.45, 0.85), 0.03, 0.7, 'rope', 6, uv=0.1)
    cz("WL_Bucket", (0, 0.45, 0.5), 0.26, 0.26, 'wood_dark', 12, uv=0.2)
    cz("WL_BucketBand", (0, 0.45, 0.55), 0.265, 0.02, 'steel', 12, uv=0.1)
    # корба
    between("WL_Crank1", (0.67, 0.45, 1.2), (0.82, 0.45, 1.2), 0.02, 'steel', seg=6, uv=0.1)
    between("WL_Crank2", (0.82, 0.45, 1.2), (0.82, 0.45, 1.0), 0.02, 'steel', seg=6, uv=0.1)
    between("WL_CrankGrip", (0.82, 0.45, 1.0), (0.95, 0.45, 1.0), 0.03, 'wood_dark', seg=6, uv=0.1)
    return one("prop_well")


def prop_hatch():
    begin()
    for i in range(5):
        bx("HT_Plank", (-0.4 + i * 0.2, 0, 0.025), (0.19, 0.9, 0.05), 'wood_worn', uv=0.4)
    for sx in (1, -1):
        bx("HT_FrameX", (0.48 * sx, 0, 0.02), (0.06, 1.0, 0.04), 'rust_metal', uv=0.4)
    for sy in (1, -1):
        bx("HT_FrameY", (0, 0.48 * sy, 0.02), (1.0, 0.06, 0.04), 'rust_metal', uv=0.4)
    for y in (-0.25, 0.25):
        bx("HT_Strap", (0, y, 0.052), (0.9, 0.07, 0.008), 'rust_metal', uv=0.3)
    torus("HT_Ring", (0, -0.34, 0.06), 0.07, 0.012, 'steel', seg=14, uv=0.1)
    bx("HT_RingBase", (0, -0.34, 0.056), (0.1, 0.05, 0.012), 'steel', uv=0.1)
    for sx in (1, -1):
        bx("HT_Hinge", (0.3 * sx, 0.4, 0.056), (0.1, 0.06, 0.012), 'steel', uv=0.1)
    return one("prop_hatch")


PROP_BUILDERS = [
    (prop_nightstand, (0.5, 0.45, 0.6)), (prop_sink, (0.6, 0.5, 0.9)), (prop_shelf_bath, (0.3, 1.0, 1.4)),
    (prop_shelf_side, (0.4, 2.0, 1.8)), (prop_bathtub, (0.8, 1.9, 0.6)), (prop_crib, (0.7, 1.3, 0.9)),
    (prop_fireplace, (1.6, 0.6, 1.4)), (prop_piano, (1.5, 0.6, 1.2)), (prop_sofa, (2.0, 0.9, 0.8)),
    (prop_table, (1.1, 2.8, 0.8)), (prop_counter, (3.0, 0.6, 0.9)), (prop_microwave, (0.45, 0.35, 0.3)),
    (prop_fridge, (0.7, 0.7, 1.8)), (prop_clock, (0.4, 0.3, 1.9)), (prop_furnace, (1.2, 1.2, 1.8)),
    (prop_car, (1.9, 4.2, 1.4)), (prop_workbench, (2.4, 0.7, 0.9)), (prop_sauna_bench, (1.6, 0.6, 0.5)),
    (prop_crossbow_table, (1.2, 0.7, 0.8)), (prop_guillotine, (1.0, 1.3, 2.4)), (prop_raven_cage, (0.9, 0.9, 1.6)),
    (prop_crate, (1.0, 1.0, 1.0)), (prop_well, (1.8, 1.8, 1.1)), (prop_hatch, (1.0, 1.0, 0.05)),
]


def build_props():
    """Кожен великий предмет -> окремий prop_*.glb (origin = центр основи)."""
    for fn, expect in PROP_BUILDERS:
        parts = fn()
        for name, obj in parts.items():
            d = obj.dimensions
            note = ""
            if abs(d.x - expect[0]) > 0.35 or abs(d.y - expect[1]) > 0.35:
                note = "   <-- УВАГА: габарити відрізняються від очікуваних %s" % (expect,)
            print("[prop] %-22s %.2f x %.2f x %.2f%s" % (name, d.x, d.y, d.z, note))
        export_individual(parts)



# ===========================================================================
#  MAIN
# ===========================================================================
def main():
    os.makedirs(OUT_DIR, exist_ok=True)
    reset_scene()
    build_materials()
    build_caretaker()
    build_items()
    build_furniture()
    build_props()
    with open(os.path.join(OUT_DIR, "manifest.json"), "w", encoding="utf-8") as f:
        json.dump(MANIFEST, f, ensure_ascii=False, indent=2)
    print("=== ГОТОВО: ", OUT_DIR)


if __name__ == "__main__":
    main()
