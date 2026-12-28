"""Blender add-on for the collision of a stage: a setting of each model, shapes of its own, and the export for Haven.
"Replace Collision and Markers from glTF" in Haven reads the file. The models themselves need MGS4-MDN.

A stage has two layers. Bullets hit the exact shape of the models, players hit a simple one. The types and surfaces
have the names of the tool that the stages of the game were made with. Their values are those that the stages of
Metal Gear Online 2 use most."""
import base64
import json
import re
from typing import NamedTuple

import bmesh
import bpy
import gpu
import numpy as np
from bpy.app.handlers import persistent
from bpy.props import BoolProperty, EnumProperty, PointerProperty, StringProperty
from bpy.types import Operator, Panel
from bpy_extras.io_utils import ExportHelper
from gpu_extras.batch import batch_for_shader
from mathutils import Matrix

bl_info = {
    "name": "Haven Collision",
    "author": "cipherxof",
    "version": (1, 0, 0),
    "blender": (5, 3, 0),
    "location": "3D View > Sidebar > Haven",
    "description": "Collision for stages of the MGS4 engine, exported for HavenStudio",
    "category": "Import-Export",
}

PREFIX = "attr_0x"
UPWARDS = 0.7               # Z of the normal from which a face is a floor
FACE_TYPE_DECAL = 0x10      # in the face type that MGS4-MDN keeps in a material
OVERLAY_OFFSET = 10         # millimetres in front of the model
OVERLAY_DEPTH = 2e-5        # and nearer in the depth buffer, which is coarse far away

# ---------------------------------------------------------------- types and surfaces

class Kind(NamedTuple):
    key: str
    label: str
    original: str
    attribute: int
    color: tuple
    text: str

KINDS = (
    Kind('FLOOR', "Floor", "CLL_FLOOR", 0x20A000834, (.18, .58, .62), "Players walk on it, and climb onto it if it is low enough"),
    Kind('WALL', "Wall", "CLL_P", 0x208202830, (.24, .16, .66), "Stops players. They can take cover behind it"),
    Kind('WALL_NO_COVER', "Wall, No Cover", "ADD_NOBEHIND", 0x20A202830, (.40, .24, .24), "Stops players. They cannot take cover behind it"),
    Kind('BORDER', "Invisible Wall", "-", 0x20A000030, (.62, .34, .74), "Keeps players inside the map"),
    Kind('NO_CLIMB', "No Climbing", "-", 0x20E000030, (.86, .30, .22), "Lies on top of something that nobody may climb"),
    Kind('RAIL', "Railing", "CLL_RAIL", 0x208402034, (.20, .46, .22), "Top of a railing that players can hang from"),
    Kind('STEP_SLOPE', "Stairs: Slope", "CLL_STEP_SLOPE", 0x208001834, (.30, .62, .70), "Ramp over the steps, which players walk on"),
    Kind('STEP_FACE', "Stairs: Steps", "CLL_STEP_FACE", 0x804, (.45, .78, .80), "The steps under the ramp, for the feet only"),
    Kind('BULLET', "Bullets", "CLL_R", 0x100840DC2, (.80, .86, .22), "Stops bullets, explosions and the camera. Players go through"),
    Kind('BULLET_NO_MARK', "Bullets, No Marks", "NODANKON", 0x100040DC2, (.56, .60, .30), "Like Bullets, without bullet marks"),
    Kind('ALL_FLOOR', "Floor for All", "CLL_PR", 0x308A42DF4, (.30, .74, .42), "Floor for players that also stops bullets and the camera"),
    Kind('ALL_WALL', "Wall for All", "CLL_PR", 0x308A42DF0, (.70, .48, .30), "Wall for players that also stops bullets and the camera"),
    Kind('CAMERA', "Camera Only", "CLL_CAMERA", 0x40000, (.28, .52, .28), "Stops only the camera"),
)
KIND = {kind.key: kind for kind in KINDS}
KIND_OF_ATTRIBUTE = {kind.attribute: kind for kind in KINDS}
OTHER_COLOR = (.55, .55, .55)

# Only names that the stages use. The notes are those of the original tool, where they are known.
SURFACES = (
    ("CONC_A", "Concrete A"), ("CONC_B", "Concrete B"), ("CONC_W", "Concrete, under water"), ("BRIC_A", "Brick"),
    ("ROCK_A", "Rock A: marble"), ("ROCK_B", "Rock B: natural"),
    ("TILE_A", "Tiles A"), ("TILE_B", "Tiles B"), ("TILE_C", "Tiles C"), ("TILE_D", "Tiles D"), ("TILE_E", "Tiles E"), ("TILE_F", "Tiles F"),
    ("SOIL_A", "Soil A"), ("SOIL_B", "Soil B: ordinary"), ("SOIL_C", "Soil C: damp"), ("SOIL_W", "Soil, under water"),
    ("SAND_A", "Sand: sandbags"), ("GRAV_A", "Gravel"),
    ("GRAS_A", "Grass A"), ("GRAS_B", "Grass B"), ("GRAS_C", "Grass C"), ("TURF_A", "Turf"), ("LEAF_A", "Leaves, fallen"), ("RLEF_A", "Leaves, in the air (bullets pass)"),
    ("WOOD_A", "Wood A: thick tree"), ("WOOD_B", "Wood B: thin tree (bullets partly pass)"), ("WOOD_C", "Wood C: boards and boxes (bullets pass)"), ("WOOD_D", "Wood D: floors and desks (bullets partly pass)"),
    ("FWOD_A", "Wood: bridges and frames"),
    ("IRON_A", "Iron A"), ("IRON_B", "Iron B"), ("IRON_C", "Iron C"), ("IRON_E", "Iron E"), ("IRON_W", "Iron, under water"),
    ("RUST_A", "Rust A"), ("RUST_B", "Rust B"), ("RUST_W", "Rust, under water"), ("TIN_A", "Tin"),
    ("FENC_A", "Fence A"), ("FENC_B", "Fence B"), ("FENC_C", "Fence C"), ("GRIL_A", "Grille"),
    ("GLAS_A", "Glass A"), ("GLAS_B", "Glass B"), ("GLAS_C", "Glass C"),
    ("PLAS_A", "Plastic A"), ("PLAS_B", "Plastic B"), ("VINL_A", "Vinyl"), ("RUBB_A", "Rubber"),
    ("PAPE_A", "Paper A"), ("PAPE_B", "Paper B"), ("PAPE_C", "Paper C"),
    ("CLOT_A", "Cloth A"), ("CLOT_B", "Cloth B"), ("CLOT_C", "Cloth C"),
    ("SNOW_A", "Snow A"), ("SNOW_B", "Snow B"), ("SNOW_C", "Snow C"), ("ICED_A", "Ice"),
    ("WATE_A", "Water A"), ("WATE_B", "Water B"), ("AIR_A", "Air A"), ("AIR_A1", "Air A1"), ("SHAT_A", "SHAT_A"), ("TLRF_A", "TLRF_A"),
)
DUSTS = (
    ("NONE", "Usual"), ("CWHT", "White"), ("CLGY", "Light Gray"), ("CGRY", "Gray"), ("CDGY", "Dark Gray"), ("CBLK", "Black"), ("CSLV", "Silver"),
    ("CLBR", "Light Brown"), ("CBRW", "Brown"), ("CDBR", "Dark Brown"), ("CYLW", "Yellow"), ("CGLD", "Gold"),
    ("CLOL", "Light Olive"), ("COLV", "Olive"), ("CDOL", "Dark Olive"), ("CLGR", "Light Green"), ("CGRN", "Green"), ("CDGR", "Dark Green"),
    ("CBLU", "Blue"), ("CDBL", "Dark Blue"), ("CRED", "Red"), ("CDRD", "Dark Red"),
)
DEFAULT_SURFACE = "CONC_A"


def material_name(attribute, surface="", dust=""):
    """The name that Haven reads: what the face does, what it is made of, and the color of its dust."""
    words = [f"{PREFIX}{attribute:X}", surface or DEFAULT_SURFACE]
    if dust and dust != "NONE":
        words.append(dust)
    return " ".join(words)


def split_name(name):
    """(attribute, surface, dust) of a collision material, or None. Unknown names stay as they are."""
    if not name.startswith(PREFIX):
        return None
    words = re.sub(r"\.\d+$", "", name).split()
    try:
        attribute = int(words[0][len(PREFIX):], 16)
    except ValueError:
        return None
    return attribute, words[1] if len(words) > 1 else "", words[2] if len(words) > 2 else ""


def is_shown(attribute, show):
    """Players and feet, or bullets and missiles. Camera walls and the like belong to neither."""
    return bool(attribute & {'PLAYERS': 0x14, 'BULLETS': 0xC0, 'BOTH': -1}[show])


def color_of(attribute):
    kind = KIND_OF_ATTRIBUTE.get(attribute)
    return kind.color if kind else OTHER_COLOR


def describe(name):
    parts = split_name(name)
    if parts is None:
        return "No type"
    kind = KIND_OF_ATTRIBUTE.get(parts[0])
    return f"{kind.label if kind else f'Other (0x{parts[0]:X})'}, {dict(SURFACES).get(parts[1], parts[1] or DEFAULT_SURFACE)}"


def collision_material(name):
    material = bpy.data.materials.get(name)
    if material is None:
        material = bpy.data.materials.new(name)
        material.diffuse_color = (*color_of(split_name(name)[0]), 1)
    return material


def is_collision_mesh(mesh):
    return any(material and split_name(material.name) for material in mesh.materials)


def is_collision_object(item):
    """A mesh that is only collision, for example the border of the map."""
    return item.type == 'MESH' and is_collision_mesh(item.data)


def is_model(item):
    return item is not None and item.type == 'MESH' and not is_collision_object(item) and not item.mgs4_edits


# ---------------------------------------------------------------- shapes

class Shape(NamedTuple):
    """Triangles in world space. Each has the number of its name in `names`."""
    vertices: np.ndarray
    triangles: np.ndarray
    names: list
    name_index: np.ndarray


def read_mesh(mesh, matrix):
    """Vertices in world space, triangles, and the material slot of each triangle."""
    vertices = np.empty(len(mesh.vertices) * 3, np.float64)
    mesh.vertices.foreach_get("co", vertices)
    matrix = np.array(matrix)
    vertices = vertices.reshape(-1, 3) @ matrix[:3, :3].T + matrix[:3, 3]
    count = len(mesh.loop_triangles)
    triangles, polygons = np.empty(count * 3, np.int32), np.empty(count, np.int32)
    mesh.loop_triangles.foreach_get("vertices", triangles)
    mesh.loop_triangles.foreach_get("polygon_index", polygons)
    slots = np.empty(len(mesh.polygons), np.int32)
    mesh.polygons.foreach_get("material_index", slots)
    triangles = triangles.reshape(-1, 3)
    if np.linalg.det(matrix[:3, :3]) < 0:
        triangles = triangles[:, ::-1]
    return vertices, triangles, slots[polygons]


def triangle_normals(vertices, triangles):
    a, b, c = (vertices[triangles[:, i]] for i in range(3))
    normals = np.cross(b - a, c - a)
    return normals / np.maximum(np.linalg.norm(normals, axis=1, keepdims=True), 1e-12)


def surface_of(material):
    return (material.mgs4_surface, material.mgs4_dust) if material else (DEFAULT_SURFACE, "NONE")


def is_decal(material):
    """Lies on another face, which has the collision."""
    face_type = material.get("mdn_faceType", 0) if material else 0
    return bool((int(face_type, 16) if isinstance(face_type, str) else face_type) & FACE_TYPE_DECAL)


def name_faces(vertices, triangles, surfaces, slots, climb):
    """Upward faces become floors, all others walls."""
    upwards = triangle_normals(vertices, triangles)[:, 2] > UPWARDS
    top = KIND['FLOOR' if climb else 'NO_CLIMB'].attribute
    names = [material_name(attribute, *surface) for surface in surfaces for attribute in (KIND['WALL'].attribute, top)]
    return Shape(vertices, triangles, names, slots * 2 + upwards)


def box_corners(item, vertices):
    """The box around the vertices, along the axes of the object."""
    matrix = np.array(item.matrix_world)
    local = (vertices - matrix[:3, 3]) @ np.linalg.inv(matrix[:3, :3]).T
    low, high = local.min(0), local.max(0)
    corners = np.array([[(low, high)[i >> axis & 1][axis] for axis in range(3)] for i in range(8)])
    return corners @ matrix[:3, :3].T + matrix[:3, 3]


BOX_FACES = ((0, 2, 3, 1), (4, 5, 7, 6), (0, 1, 5, 4), (3, 2, 6, 7), (2, 0, 4, 6), (1, 3, 7, 5))


def model_shapes(item, depsgraph):
    """What the settings of a model make: (shape for players or None, shape for bullets or None)."""
    players = bullets = None
    if item.mgs4_players == 'OWN' and item.mgs4_shape:
        players = own_shape(item.mgs4_shape, item.matrix_world)
    if not item.mgs4_bullets and item.mgs4_players not in {'BOX', 'MODEL'}:
        return players, bullets

    source = item.evaluated_get(depsgraph)
    mesh = source.to_mesh()
    try:
        vertices, triangles, slots = read_mesh(mesh, item.matrix_world)
        materials = list(mesh.materials) or [None]
    finally:
        source.to_mesh_clear()
    slots = np.minimum(slots, len(materials) - 1)
    solid = ~np.array([is_decal(material) for material in materials])[slots]
    triangles, slots = triangles[solid], slots[solid]
    if not len(triangles):
        return players, bullets
    surfaces = [surface_of(material) for material in materials]

    if item.mgs4_bullets:
        bullets = Shape(vertices, triangles, [material_name(KIND['BULLET'].attribute, *surface) for surface in surfaces], slots)
    if item.mgs4_players == 'MODEL':
        players = name_faces(vertices, triangles, surfaces, slots, item.mgs4_climb)
    elif item.mgs4_players == 'BOX':
        corners = box_corners(item, vertices[np.unique(triangles)])
        faces = np.array([half for a, b, c, d in BOX_FACES for half in ((a, b, c), (a, c, d))])
        if np.linalg.det(np.array(item.matrix_world)[:3, :3]) < 0:
            faces = faces[:, ::-1]
        a, b, c = (vertices[triangles[:, i]] for i in range(3))
        areas = np.bincount(slots, np.linalg.norm(np.cross(b - a, c - a), axis=1), len(surfaces))
        players = name_faces(corners, faces, [surfaces[int(areas.argmax())]], np.zeros(len(faces), np.int32), item.mgs4_climb)
    return players, bullets


def own_shape(mesh, matrix):
    """The faces of a collision mesh. Faces without a type become floors and walls."""
    vertices, triangles, slots = read_mesh(mesh, matrix)
    materials = list(mesh.materials) or [None]
    slots = np.minimum(slots, len(materials) - 1)
    upwards = triangle_normals(vertices, triangles)[:, 2] > UPWARDS
    names = []
    for material in materials:
        typed = material and split_name(material.name)
        names += [re.sub(r"\.\d+$", "", material.name)] * 2 if typed else [material_name(KIND[key].attribute) for key in ('WALL', 'FLOOR')]
    return Shape(vertices, triangles, names, slots * 2 + upwards)


def has_collision(item):
    return item.type == 'MESH' and not item.mgs4_edits and (item.mgs4_bullets or item.mgs4_players != 'NONE')


def write_mesh(mesh, shape, matrix=None):
    """Fills a mesh with a shape, moved by the matrix. Two triangles of one flat face become a quad again."""
    vertices = shape.vertices
    if matrix is not None:
        matrix = np.array(matrix)
        vertices = vertices @ matrix[:3, :3].T + matrix[:3, 3]
    used = sorted(set(shape.name_index.tolist()))
    names = list(dict.fromkeys(shape.names[i] for i in used))
    slot = {i: names.index(shape.names[i]) for i in used}
    triangles = shape.triangles
    if matrix is not None and np.linalg.det(matrix[:3, :3]) < 0:
        triangles = triangles[:, ::-1]
    mesh.clear_geometry()
    mesh.materials.clear()
    for name in names:
        mesh.materials.append(collision_material(name))
    mesh.from_pydata(vertices.tolist(), [], triangles.tolist())
    mesh.polygons.foreach_set("material_index", np.array([slot[i] for i in shape.name_index.tolist()], np.int32))
    edit = bmesh.new()
    edit.from_mesh(mesh)
    bmesh.ops.delete(edit, geom=[v for v in edit.verts if not v.link_faces], context='VERTS')
    bmesh.ops.join_triangles(edit, faces=edit.faces[:], cmp_materials=True, angle_face_threshold=.01, angle_shape_threshold=.8)
    edit.to_mesh(mesh)
    edit.free()
    mesh.update()


# ---------------------------------------------------------------- export

def blender_to_gltf(vertices):
    return np.stack([vertices[:, 0], vertices[:, 2], -vertices[:, 1]], 1).astype("<f4")


def build_gltf(shapes, markers):
    """One file with a node for each shape, and an empty node for each marker."""
    buffer = bytearray()
    gltf = {"asset": {"version": "2.0", "generator": "Haven Collision"}, "scene": 0, "scenes": [{"nodes": []}], "nodes": [],
            "meshes": [], "materials": [], "accessors": [], "bufferViews": [], "buffers": []}
    materials = {}

    def add(array, kind, component, target):
        gltf["bufferViews"].append({"buffer": 0, "byteOffset": len(buffer), "byteLength": array.nbytes, "target": target})
        accessor = {"bufferView": len(gltf["bufferViews"]) - 1, "componentType": component, "count": len(array), "type": kind}
        if kind == "VEC3":
            accessor.update(min=array.min(0).tolist(), max=array.max(0).tolist())
        buffer.extend(array.tobytes())
        gltf["accessors"].append(accessor)
        return len(gltf["accessors"]) - 1

    for name, shape in shapes:
        primitives = {}
        for i in sorted(set(shape.name_index.tolist())):
            primitives.setdefault(shape.names[i], []).append(i)
        mesh = {"name": name, "primitives": []}
        for material, indices in primitives.items():
            used, triangles = np.unique(shape.triangles[np.isin(shape.name_index, indices)], return_inverse=True)
            if material not in materials:
                materials[material] = len(gltf["materials"])
                gltf["materials"].append({"name": material})
            mesh["primitives"].append({
                "attributes": {"POSITION": add(blender_to_gltf(shape.vertices[used]), "VEC3", 5126, 34962)},
                "indices": add(triangles.reshape(-1).astype("<u4"), "SCALAR", 5125, 34963),
                "material": materials[material]})
        gltf["nodes"].append({"name": name, "mesh": len(gltf["meshes"])})
        gltf["meshes"].append(mesh)
    for name, matrix in markers:
        position, rotation, _ = matrix.decompose()
        gltf["nodes"].append({"name": name, "translation": [position.x, position.z, -position.y],
                              "rotation": [rotation.x, rotation.z, -rotation.y, rotation.w]})
    gltf["scenes"][0]["nodes"] = list(range(len(gltf["nodes"])))
    gltf["buffers"].append({"byteLength": len(buffer), "uri": "data:application/octet-stream;base64," + base64.b64encode(buffer).decode()})
    return json.dumps(gltf)


def collect(scene, depsgraph):
    shapes, markers = [], []
    for item in scene.objects:
        if item.type == 'EMPTY' and item.name.startswith("PRP_"):
            markers.append((item.name, item.matrix_world.copy()))
        elif item.type != 'MESH' or item.mgs4_edits:
            continue
        elif is_collision_object(item):
            source = item.evaluated_get(depsgraph)
            shapes.append((item.name, own_shape(source.to_mesh(), item.matrix_world)))
            source.to_mesh_clear()
        elif has_collision(item):
            shapes += [(item.name, shape) for shape in model_shapes(item, depsgraph) if shape]
    return [(name, shape) for name, shape in shapes if len(shape.triangles)], markers


class ExportCollision(Operator, ExportHelper):
    """Export the collision of all models, all other collision objects and the markers of the stage for Haven"""
    bl_idname = "export_scene.mgs4_collision"
    bl_label = "Export Collision"
    filename_ext = ".gltf"

    filter_glob: StringProperty(default="*.gltf", options={'HIDDEN'})

    def invoke(self, context, event):
        if not self.filepath:
            self.filepath = "collision.gltf"
        return super().invoke(context, event)

    def execute(self, context):
        if context.mode != 'OBJECT':
            bpy.ops.object.mode_set(mode='OBJECT')
        shapes, markers = collect(context.scene, context.evaluated_depsgraph_get())
        if not shapes:
            self.report({'ERROR'}, "Nothing in the scene has collision")
            return {'CANCELLED'}
        with open(self.filepath, "w", encoding="utf-8") as file:
            file.write(build_gltf(shapes, markers))
        self.report({'INFO'}, f"{sum(len(shape.triangles) for _, shape in shapes)} collision triangles, {len(markers)} markers")
        return {'FINISHED'}


# ---------------------------------------------------------------- operators for models

class SetModelCollision(Operator):
    bl_idname = "mgs4.set_model_collision"
    bl_label = "Set Collision"
    bl_options = {'REGISTER', 'UNDO'}

    players: EnumProperty(items=[(key, key, "") for key in ('KEEP', 'NONE', 'BOX', 'MODEL', 'OWN')], default='KEEP')
    bullets: EnumProperty(items=[(key, key, "") for key in ('KEEP', 'OFF', 'ON')], default='KEEP')

    @classmethod
    def description(cls, context, properties):
        return {
            'NONE': "Players walk through the selected models",
            'BOX': "Players hit a box around each selected model. It follows when the model changes",
            'MODEL': "Players hit the exact shape of the selected models. For floors, walls and other simple shapes",
            'OWN': "Players hit a shape that you have made with Edit Shape",
        }.get(properties.players) or {
            'OFF': "Bullets go through the selected models",
            'ON': "Bullets hit the exact shape of the selected models",
        }.get(properties.bullets, "")

    def execute(self, context):
        for item in models(context):
            if self.players == 'OWN' and item.mgs4_shape is None:
                continue
            if self.players != 'KEEP':
                item.mgs4_players = self.players
            if self.bullets != 'KEEP':
                item.mgs4_bullets = self.bullets == 'ON'
        return {'FINISHED'}


def models(context):
    return [item for item in {*context.selected_objects, context.object} if is_model(item)]


class EditShape(Operator):
    """Change what players hit. Starts with the shape that the model has now, or with a box"""
    bl_idname = "mgs4.edit_shape"
    bl_label = "Edit Shape"
    bl_options = {'REGISTER', 'UNDO'}

    @classmethod
    def poll(cls, context):
        return context.mode == 'OBJECT' and is_model(context.object)

    def execute(self, context):
        model = context.object
        if model.mgs4_players != 'OWN' or model.mgs4_shape is None:
            if model.mgs4_players in {'NONE', 'OWN'}:
                model.mgs4_players = 'BOX'
            shape, _ = model_shapes(model, context.evaluated_depsgraph_get())
            if shape is None:
                self.report({'ERROR'}, "The model has no faces")
                return {'CANCELLED'}
            mesh = bpy.data.meshes.new("collision of " + model.name)
            write_mesh(mesh, shape, model.matrix_world.inverted_safe())
            model.mgs4_shape = mesh
            model.mgs4_players = 'OWN'
        editor = bpy.data.objects.new("collision of " + model.name, model.mgs4_shape)
        editor.mgs4_edits = model
        editor.matrix_world = model.matrix_world
        editor.show_wire = editor.show_all_edges = True
        context.scene.collection.objects.link(editor)
        for item in context.selected_objects:
            item.select_set(False)
        context.view_layer.objects.active = editor
        editor.select_set(True)
        bpy.ops.object.mode_set(mode='EDIT')
        context.tool_settings.mesh_select_mode = False, False, True
        return {'FINISHED'}


class FinishShape(Operator):
    """Go back to the model"""
    bl_idname = "mgs4.finish_shape"
    bl_label = "Done"
    bl_options = {'REGISTER', 'UNDO'}

    @classmethod
    def poll(cls, context):
        return context.object is not None and context.object.mgs4_edits is not None

    def execute(self, context):
        if context.mode != 'OBJECT':
            bpy.ops.object.mode_set(mode='OBJECT')
        editor, model = context.object, context.object.mgs4_edits
        bpy.data.objects.remove(editor)
        if model.name in context.view_layer.objects:
            context.view_layer.objects.active = model
            model.select_set(True)
        return {'FINISHED'}


class SeparateShape(Operator):
    """Give this model a copy of the shape, so that the other models keep theirs"""
    bl_idname = "mgs4.separate_shape"
    bl_label = "Make Own Copy"
    bl_options = {'REGISTER', 'UNDO'}

    def execute(self, context):
        context.object.mgs4_shape = context.object.mgs4_shape.copy()
        return {'FINISHED'}


class AttachShape(Operator):
    """Make the selected collision objects the shape of the active model. From then on they move with it"""
    bl_idname = "mgs4.attach_shape"
    bl_label = "Attach Selected Collision"
    bl_options = {'REGISTER', 'UNDO'}

    @classmethod
    def poll(cls, context):
        return context.mode == 'OBJECT' and is_model(context.object) and any(is_collision_object(item) for item in context.selected_objects)

    def execute(self, context):
        model = context.object
        items = [item for item in context.selected_objects if is_collision_object(item) and not item.mgs4_edits]
        depsgraph = context.evaluated_depsgraph_get()
        shapes = []
        if model.mgs4_players == 'OWN' and model.mgs4_shape:
            shapes.append(own_shape(model.mgs4_shape, model.matrix_world))
        for item in items:
            source = item.evaluated_get(depsgraph)
            shapes.append(own_shape(source.to_mesh(), item.matrix_world))
            source.to_mesh_clear()
        first_vertex = np.cumsum([0] + [len(shape.vertices) for shape in shapes])
        first_name = np.cumsum([0] + [len(shape.names) for shape in shapes])
        joined = Shape(np.concatenate([shape.vertices for shape in shapes]),
                       np.concatenate([shape.triangles + start for shape, start in zip(shapes, first_vertex)]),
                       [name for shape in shapes for name in shape.names],
                       np.concatenate([shape.name_index + start for shape, start in zip(shapes, first_name)]))
        mesh = bpy.data.meshes.new("collision of " + model.name)
        write_mesh(mesh, joined, model.matrix_world.inverted_safe())
        model.mgs4_shape = mesh
        model.mgs4_players = 'OWN'
        for item in items:
            bpy.data.objects.remove(item)
        return {'FINISHED'}


# ---------------------------------------------------------------- operators for faces

def can_edit_faces(item):
    """Not the models: a type would take the place of their texture."""
    return item is not None and item.type == 'MESH' and (item.mgs4_edits or is_collision_object(item) or not any(item.data.materials))


def slot_name(mesh, index):
    material = mesh.materials[index] if index < len(mesh.materials) else None
    return material.name if material else ""


class SetFaces(Operator):
    bl_idname = "mgs4.set_faces"
    bl_label = "Set Faces"
    bl_options = {'REGISTER', 'UNDO'}

    what: EnumProperty(items=[('TYPE', "Type", ""), ('SURFACE', "Surface", "")])

    @classmethod
    def description(cls, context, properties):
        where = "selected faces" if context.mode == 'EDIT_MESH' else "whole object"
        return f"Give the {'type' if properties.what == 'TYPE' else 'surface and dust'} above to the {where}"

    @classmethod
    def poll(cls, context):
        return context.mode in {'OBJECT', 'EDIT_MESH'} and can_edit_faces(context.object)

    def execute(self, context):
        scene, mesh = context.scene, context.object.data
        editing = context.mode == 'EDIT_MESH'
        edit = bmesh.from_edit_mesh(mesh) if editing else bmesh.new()
        if not editing:
            edit.from_mesh(mesh)
        edit.normal_update()
        faces = [face for face in edit.faces if face.select or not editing]
        turn = context.object.matrix_world.to_3x3().inverted_safe().transposed()
        slots = {}
        for face in faces:
            upwards = (turn @ face.normal).normalized().z > UPWARDS
            key = (face.material_index, upwards)
            if key not in slots:
                old = split_name(slot_name(mesh, face.material_index)) or (KIND['FLOOR' if upwards else 'WALL'].attribute, "", "")
                if self.what == 'TYPE':
                    name = material_name(KIND[scene.mgs4_kind].attribute, *old[1:])
                else:
                    name = material_name(old[0], scene.mgs4_surface, scene.mgs4_dust)
                index = next((i for i, material in enumerate(mesh.materials) if material and material.name == name), -1)
                if index < 0:
                    mesh.materials.append(collision_material(name))
                    index = len(mesh.materials) - 1
                slots[key] = index
            face.material_index = slots[key]
        if editing:
            bmesh.update_edit_mesh(mesh, loop_triangles=False)
        else:
            edit.to_mesh(mesh)
            edit.free()
        if not faces:
            self.report({'WARNING'}, "No faces are selected")
        return {'FINISHED'}


def active_face(context):
    if context.mode != 'EDIT_MESH':
        return None
    return bmesh.from_edit_mesh(context.object.data).faces.active


class PickFace(Operator):
    """Take over the type and surface of the active face"""
    bl_idname = "mgs4.pick_face"
    bl_label = "Pick"
    bl_options = {'REGISTER', 'UNDO'}

    @classmethod
    def poll(cls, context):
        return can_edit_faces(context.object) and active_face(context) is not None

    def execute(self, context):
        parts = split_name(slot_name(context.object.data, active_face(context).material_index))
        if parts is None:
            return {'CANCELLED'}
        scene = context.scene
        if parts[0] in KIND_OF_ATTRIBUTE:
            scene.mgs4_kind = KIND_OF_ATTRIBUTE[parts[0]].key
        if parts[1] in dict(SURFACES):
            scene.mgs4_surface = parts[1]
        scene.mgs4_dust = parts[2] if parts[2] in dict(DUSTS) else "NONE"
        return {'FINISHED'}


class SelectFaces(Operator):
    """Select all faces with the type of the active face"""
    bl_idname = "mgs4.select_faces"
    bl_label = "Select Same Type"
    bl_options = {'REGISTER', 'UNDO'}

    poll = PickFace.poll

    def execute(self, context):
        mesh = context.object.data
        edit = bmesh.from_edit_mesh(mesh)
        wanted = (split_name(slot_name(mesh, edit.faces.active.material_index)) or (None,))[0]
        for face in edit.faces:
            face.select = (split_name(slot_name(mesh, face.material_index)) or (None,))[0] == wanted
        edit.select_flush_mode()
        bmesh.update_edit_mesh(mesh, loop_triangles=False, destructive=False)
        return {'FINISHED'}


# ---------------------------------------------------------------- overlay

_batches = {}       # of each model: what it was made from, and what is drawn
_handler = None


def overlay_batches(shape, show):
    shown = np.array([is_shown(split_name(name)[0], show) for name in shape.names])[shape.name_index]
    if not shown.any():
        return None
    shape = shape._replace(triangles=shape.triangles[shown], name_index=shape.name_index[shown])
    normals = triangle_normals(shape.vertices, shape.triangles)
    corners = shape.vertices[shape.triangles] + normals[:, None] * OVERLAY_OFFSET
    colors = np.array([(*color_of(split_name(name)[0]), .45) for name in shape.names], np.float32)
    fill = batch_for_shader(gpu.shader.from_builtin('FLAT_COLOR'), 'TRIS', {
        "pos": corners.reshape(-1, 3).astype(np.float32), "color": np.repeat(colors[shape.name_index], 3, 0)})
    # The outlines, without the diagonals of flat faces.
    ends = shape.triangles[:, ((0, 1), (1, 2), (2, 0))].reshape(-1, 2)
    owner = np.repeat(np.arange(len(shape.triangles)), 3)
    _, first, edge = np.unique(np.sort(ends, 1), axis=0, return_index=True, return_inverse=True)
    edge = edge.reshape(-1)
    flat = (normals[owner] * normals[owner[first[edge]]]).sum(1) > .999
    inner = (np.bincount(edge, flat) == np.bincount(edge)) & (np.bincount(edge) > 1)
    keep = first[~inner]
    lines = shape.vertices[ends[keep]] + normals[owner[keep]][:, None] * OVERLAY_OFFSET
    outline = batch_for_shader(gpu.shader.from_builtin('UNIFORM_COLOR'), 'LINES', {"pos": lines.reshape(-1, 3).astype(np.float32)})
    return fill, outline


def draw_overlay():
    context = bpy.context
    show = context.scene.mgs4_show_collision
    if show == 'OFF' or not context.space_data.overlay.show_overlays:
        return
    edited = {item.mgs4_edits for item in context.view_layer.objects if item.mgs4_edits}
    depsgraph = context.evaluated_depsgraph_get()
    gpu.state.blend_set('ALPHA')
    gpu.state.depth_test_set('LESS_EQUAL')
    gpu.matrix.push_projection()
    gpu.matrix.load_projection_matrix(Matrix.Translation((0, 0, -OVERLAY_DEPTH)) @ gpu.matrix.get_projection_matrix())
    for item in context.view_layer.objects:
        if not has_collision(item) or item in edited or not item.visible_get() or item.mode != 'OBJECT':
            continue
        key = (*(value for row in item.matrix_world for value in row), item.mgs4_players, item.mgs4_bullets, item.mgs4_climb, show,
               item.mgs4_shape.session_uid if item.mgs4_shape else 0)
        if _batches.get(item.session_uid, (None,))[0] != key:
            _batches[item.session_uid] = key, [batches for shape in model_shapes(item, depsgraph) if shape
                                               for batches in [overlay_batches(shape, show)] if batches]
        for fill, outline in _batches[item.session_uid][1]:
            fill.draw(gpu.shader.from_builtin('FLAT_COLOR'))
            shader = gpu.shader.from_builtin('UNIFORM_COLOR')
            shader.uniform_float("color", (0, 0, 0, .7))
            outline.draw(shader)
    gpu.matrix.pop_projection()
    gpu.state.depth_test_set('NONE')
    gpu.state.blend_set('NONE')


@persistent
def forget_changed(scene, depsgraph):
    """What is drawn is made again when a mesh or the surface of a material has changed."""
    if not _batches:
        return
    if any(isinstance(update.id, bpy.types.Material) for update in depsgraph.updates):
        _batches.clear()
        return
    changed = {update.id.original for update in depsgraph.updates if update.is_updated_geometry}
    if changed:
        for item in scene.objects:
            if item in changed or item.type == 'MESH' and (item.data in changed or item.mgs4_shape in changed):
                _batches.pop(item.session_uid, None)


@persistent
def forget_all(*_):
    _batches.clear()


# ---------------------------------------------------------------- panels

_icons = None


def kind_icon(kind):
    """A square in the color of the type."""
    icon = _icons.get(kind.key)
    if icon is None:
        icon = _icons.new(kind.key)
        icon.icon_size = 16, 16
        icon.icon_pixels_float = [value for _ in range(256) for value in (*kind.color, 1)]
    return icon.icon_id


_kind_items = []


def kind_items(self, context):
    if not _kind_items:
        _kind_items.extend((kind.key, kind.label, f"{kind.text}\n{kind.original}, 0x{kind.attribute:X}", kind_icon(kind), i)
                           for i, kind in enumerate(KINDS))
    return _kind_items


class CollisionPanel(Panel):
    bl_label = "Collision"
    bl_idname = "VIEW3D_PT_mgs4_collision"
    bl_space_type = 'VIEW_3D'
    bl_region_type = 'UI'
    bl_category = "Haven"

    def draw(self, context):
        layout = self.layout
        row = layout.row(align=True)
        row.label(text="Show")
        row.prop(context.scene, "mgs4_show_collision", expand=True)
        item = context.object
        if item is not None and item.mgs4_edits:
            row = layout.row()
            row.label(text=item.mgs4_edits.name, icon='MESH_CUBE')
            row.operator(FinishShape.bl_idname, icon='CHECKMARK')
            self.draw_faces(context, layout)
        elif is_model(item):
            self.draw_model(context, layout, item)
            if can_edit_faces(item):
                layout.separator()
                layout.label(text="Or make it only collision:")
                self.draw_faces(context, layout)
        elif can_edit_faces(item):
            layout.label(text=item.name + ": only collision", icon='MOD_PHYSICS')
            self.draw_faces(context, layout)
        layout.separator()
        layout.operator(ExportCollision.bl_idname, icon='EXPORT')

    def draw_model(self, context, layout, item):
        count = len(models(context))
        layout.label(text=item.name if count < 2 else f"{count} models", icon='MESH_CUBE')
        column = layout.column(align=True)
        column.label(text="Players hit")
        row = column.row(align=True)
        for key, text in (('NONE', "Nothing"), ('BOX', "Box"), ('MODEL', "Model"), ('OWN', "Own")):
            part = row.row(align=True)
            part.enabled = key != 'OWN' or item.mgs4_shape is not None
            part.operator(SetModelCollision.bl_idname, text=text, depress=item.mgs4_players == key).players = key
        column = layout.column(align=True)
        column.label(text="Bullets hit")
        row = column.row(align=True)
        row.operator(SetModelCollision.bl_idname, text="Nothing", depress=not item.mgs4_bullets).bullets = 'OFF'
        row.operator(SetModelCollision.bl_idname, text="Model", depress=item.mgs4_bullets).bullets = 'ON'
        if item.mgs4_players == 'OWN' and item.mgs4_shape and any(
                is_shown(parts[0], 'BULLETS') for parts in map(split_name, item.mgs4_shape.materials.keys()) if parts):
            column.label(text="Its own shape stops bullets too")
        if item.mgs4_players in {'BOX', 'MODEL'}:
            layout.prop(item, "mgs4_climb")
        layout.operator(EditShape.bl_idname, icon='EDITMODE_HLT')
        if item.mgs4_players == 'OWN' and item.mgs4_shape and item.mgs4_shape.users > 1:
            row = layout.row()
            row.label(text=f"Shared by {item.mgs4_shape.users} models")
            row.operator(SeparateShape.bl_idname)
        if AttachShape.poll(context):
            layout.operator(AttachShape.bl_idname, icon='LINKED')

    def draw_faces(self, context, layout):
        scene = context.scene
        face = active_face(context)
        if face is not None:
            layout.label(text=describe(slot_name(context.object.data, face.material_index)), icon='FACESEL')
            row = layout.row(align=True)
            row.operator(PickFace.bl_idname, icon='EYEDROPPER')
            row.operator(SelectFaces.bl_idname)
        layout.column(align=True).prop(scene, "mgs4_kind", expand=True)
        layout.operator(SetFaces.bl_idname, text="Set Type", icon='CHECKMARK').what = 'TYPE'
        column = layout.column(align=True)
        column.prop(scene, "mgs4_surface", text="")
        column.prop(scene, "mgs4_dust")
        column.operator(SetFaces.bl_idname, text="Set Surface", icon='CHECKMARK').what = 'SURFACE'


class SurfacePanel(Panel):
    """What bullets and feet find on the faces with this material."""
    bl_label = "Collision Surface"
    bl_idname = "MATERIAL_PT_mgs4_surface"
    bl_space_type = 'PROPERTIES'
    bl_region_type = 'WINDOW'
    bl_context = "material"

    @classmethod
    def poll(cls, context):
        return context.material is not None

    def draw(self, context):
        self.layout.use_property_split = True
        self.layout.prop(context.material, "mgs4_surface")
        self.layout.prop(context.material, "mgs4_dust")


def draw_export_menu(self, context):
    self.layout.operator(ExportCollision.bl_idname, text="Haven Collision (.gltf)")


# ---------------------------------------------------------------- registration

CLASSES = (ExportCollision, SetModelCollision, EditShape, FinishShape, SeparateShape, AttachShape,
           SetFaces, PickFace, SelectFaces, CollisionPanel, SurfacePanel)


def surface_property():
    return EnumProperty(name="Surface", description="What it is made of. Decides the sound of steps and the look of bullet marks",
                        items=[(key, label, key) for key, label in SURFACES], default=DEFAULT_SURFACE)


def dust_property():
    return EnumProperty(name="Dust", description="The color of the dust when a bullet hits",
                        items=[(key, label, key) for key, label in DUSTS], default="NONE")


def register():
    global _icons, _handler
    import bpy.utils.previews
    _icons = bpy.utils.previews.new()
    for item in CLASSES:
        bpy.utils.register_class(item)
    bpy.types.Object.mgs4_players = EnumProperty(
        name="Players Hit", items=[('NONE', "Nothing", ""), ('BOX', "Box", ""), ('MODEL', "Model", ""), ('OWN', "Own Shape", "")])
    bpy.types.Object.mgs4_bullets = BoolProperty(name="Bullets Hit the Model")
    bpy.types.Object.mgs4_climb = BoolProperty(
        name="Players Can Climb On It", description="Off: nobody gets onto the top", default=True)
    bpy.types.Object.mgs4_shape = PointerProperty(name="Own Shape", type=bpy.types.Mesh)
    bpy.types.Object.mgs4_edits = PointerProperty(name="Model Being Edited", type=bpy.types.Object)
    bpy.types.Material.mgs4_surface = surface_property()
    bpy.types.Material.mgs4_dust = dust_property()
    bpy.types.Scene.mgs4_kind = EnumProperty(name="Type", items=kind_items)
    bpy.types.Scene.mgs4_surface = surface_property()
    bpy.types.Scene.mgs4_dust = dust_property()
    bpy.types.Scene.mgs4_show_collision = EnumProperty(name="Show Collision", default='OFF', items=[
        ('OFF', "Off", "Do not show collision"), ('PLAYERS', "Players", "Show what players hit"),
        ('BULLETS', "Bullets", "Show what bullets hit"), ('BOTH', "Both", "Show all collision")])
    bpy.types.TOPBAR_MT_file_export.append(draw_export_menu)
    bpy.app.handlers.depsgraph_update_post.append(forget_changed)
    for handlers in (bpy.app.handlers.load_post, bpy.app.handlers.undo_post, bpy.app.handlers.redo_post):
        handlers.append(forget_all)
    if not bpy.app.background:
        _handler = bpy.types.SpaceView3D.draw_handler_add(draw_overlay, (), 'WINDOW', 'POST_VIEW')


def unregister():
    global _icons, _handler
    if _handler:
        bpy.types.SpaceView3D.draw_handler_remove(_handler, 'WINDOW')
        _handler = None
    for handlers in (bpy.app.handlers.load_post, bpy.app.handlers.undo_post, bpy.app.handlers.redo_post):
        handlers.remove(forget_all)
    bpy.app.handlers.depsgraph_update_post.remove(forget_changed)
    bpy.types.TOPBAR_MT_file_export.remove(draw_export_menu)
    for owner, names in ((bpy.types.Scene, ("mgs4_kind", "mgs4_surface", "mgs4_dust", "mgs4_show_collision")),
                         (bpy.types.Material, ("mgs4_surface", "mgs4_dust")),
                         (bpy.types.Object, ("mgs4_players", "mgs4_bullets", "mgs4_climb", "mgs4_shape", "mgs4_edits"))):
        for name in names:
            delattr(owner, name)
    for item in reversed(CLASSES):
        bpy.utils.unregister_class(item)
    bpy.utils.previews.remove(_icons)
    _icons = None
    _kind_items.clear()
    _batches.clear()


if __name__ == "__main__":
    register()
