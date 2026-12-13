"""AI Room Asset Kit - Blender side of the AI Room asset pipeline.

The kit keeps one contract: a recipe JSON lists the steps that turn a source
model into a package-ready GLB. The same code powers the Blender UI panel and
the headless runner (`tools/blender/run_recipe.py`), so an asset produced in
the editor and one produced by CI cannot drift apart.

Design rules:
- Metric scale, +Y up on export. AI Room scenes are metres.
- Geometry gets real bevels and weighted normals; flat box edges are what make
  procedural rooms read as grey boxes.
- Materials stay Principled BSDF. The glTF exporter maps them directly to PBR,
  which the player converts to the toon ramp at runtime.
"""

import math
import os

import bmesh
import bpy

bl_info = {
    "name": "AI Room Asset Kit",
    "author": "AIRoom",
    "version": (0, 1, 0),
    "blender": (4, 2, 0),
    "location": "View3D > Sidebar > AI Room",
    "description": "Prepare GLB assets for AI Room packages",
    "category": "Import-Export",
}


# ---------------------------------------------------------------- scene utils
def reset_scene():
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    for datablocks in (
        bpy.data.meshes,
        bpy.data.materials,
        bpy.data.images,
        bpy.data.textures,
    ):
        for block in list(datablocks):
            if block.users == 0:
                datablocks.remove(block)


def mesh_objects():
    return [obj for obj in bpy.context.scene.objects if obj.type == "MESH"]


def activate(obj):
    bpy.ops.object.select_all(action="DESELECT")
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj


def apply_scale(obj):
    activate(obj)
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)


# ------------------------------------------------------------------- import
def import_glb(path):
    if not os.path.isfile(path):
        raise FileNotFoundError(path)
    bpy.ops.import_scene.gltf(filepath=path)
    imported = [obj for obj in bpy.context.selected_objects if obj.type == "MESH"]
    for obj in imported:
        apply_scale(obj)
    return imported


# ------------------------------------------------------------------ prepare
def weld_vertices(obj, distance=1e-5):
    """Merge split vertices so bevel can see shared edges.

    glbkit-style exporters write every face with its own four vertices. A Bevel
    modifier on that mesh has no connected edges and silently produces nothing,
    which is exactly the flat-box look we are trying to remove.
    """
    mesh = obj.data
    bm = bmesh.new()
    bm.from_mesh(mesh)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=distance)
    bm.to_mesh(mesh)
    bm.free()
    mesh.update()


def prepare_object(obj, bevel_width=0.004, bevel_segments=2, angle_deg=35.0,
                   smooth_angle=40.0, harden_normals=True, weld_distance=1e-5):
    """Bevel hard edges, then smooth with angle-aware weighted normals.

    The bevel width is in metres. `use_clamp_overlap` keeps thin shelves from
    folding into themselves, which is the common failure on furniture.
    """
    activate(obj)
    weld_vertices(obj, weld_distance)

    if bevel_width > 0.0:
        bevel = obj.modifiers.new("AI Room Bevel", "BEVEL")
        bevel.width = bevel_width
        bevel.segments = bevel_segments
        bevel.limit_method = "ANGLE"
        bevel.angle_limit = math.radians(angle_deg)
        bevel.harden_normals = harden_normals
        bevel.use_clamp_overlap = True
        bevel.miter_outer = "MITER_ARC"
        bpy.ops.object.modifier_apply(modifier=bevel.name)

    # Smooth by angle replaces the removed auto-smooth flag in Blender 4.1+.
    if smooth_angle > 0.0:
        bpy.ops.object.shade_smooth_by_angle(angle=math.radians(smooth_angle))

    weighted = obj.modifiers.new("AI Room Weighted Normal", "WEIGHTED_NORMAL")
    weighted.keep_sharp = True
    weighted.weight = 50
    bpy.ops.object.modifier_apply(modifier=weighted.name)


def prepare_all(**kwargs):
    prepared = 0
    for obj in mesh_objects():
        prepare_object(obj, **kwargs)
        prepared += 1
    return prepared


# ---------------------------------------------------------------- materials
def _principled(material):
    material.use_nodes = True
    node = material.node_tree.nodes.get("Principled BSDF")
    if node is None:
        for candidate in material.node_tree.nodes:
            if candidate.type == "BSDF_PRINCIPLED":
                node = candidate
                break
    return node


def _image_node(nodes, links, path, label, non_color=False):
    node = nodes.new("ShaderNodeTexImage")
    node.label = label
    node.image = bpy.data.images.load(path, check_existing=True)
    if non_color:
        node.image.colorspace_settings.name = "Non-Color"
    return node


def author_pbr(material, base_color=None, roughness=None, metallic=None,
               albedo=None, normal=None, roughness_map=None, metallic_map=None):
    """Author or update a Principled BSDF material that the glTF exporter maps cleanly."""
    if material is None:
        return None
    bsdf = _principled(material)
    if bsdf is None:
        return material

    if base_color is not None:
        rgb = _srgb_to_linear(base_color)
        bsdf.inputs["Base Color"].default_value = (*rgb, 1.0)
    if roughness is not None:
        bsdf.inputs["Roughness"].default_value = float(roughness)
    if metallic is not None:
        bsdf.inputs["Metallic"].default_value = float(metallic)

    nodes = material.node_tree.nodes
    links = material.node_tree.links
    if albedo:
        tex = _image_node(nodes, links, albedo, "Base Color")
        links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    if roughness_map:
        tex = _image_node(nodes, links, roughness_map, "Roughness", non_color=True)
        links.new(tex.outputs["Color"], bsdf.inputs["Roughness"])
    if metallic_map:
        tex = _image_node(nodes, links, metallic_map, "Metallic", non_color=True)
        links.new(tex.outputs["Color"], bsdf.inputs["Metallic"])
    if normal:
        tex = _image_node(nodes, links, normal, "Normal", non_color=True)
        normal_node = nodes.new("ShaderNodeNormalMap")
        normal_node.inputs["Strength"].default_value = 1.0
        links.new(tex.outputs["Color"], normal_node.inputs["Color"])
        links.new(normal_node.outputs["Normal"], bsdf.inputs["Normal"])
    return material


def author_materials(match="*", **kwargs):
    touched = 0
    for material in bpy.data.materials:
        if material.users == 0:
            continue
        if match not in ("", "*") and match.lower() not in material.name.lower():
            continue
        author_pbr(material, **kwargs)
        touched += 1
    return touched


def _srgb_to_linear(hex_color):
    value = hex_color.lstrip("#")
    out = []
    for index in (0, 2, 4):
        channel = int(value[index:index + 2], 16) / 255.0
        out.append(channel / 12.92 if channel <= 0.04045
                   else ((channel + 0.055) / 1.055) ** 2.4)
    return tuple(out)


# ------------------------------------------------------------------- export
def export_glb(path, selected_only=False):
    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    kwargs = dict(
        filepath=path,
        export_format="GLB",
        use_selection=selected_only,
        export_apply=True,
        export_yup=True,
        export_normals=True,
        export_texcoords=True,
        export_materials="EXPORT",
        export_image_format="AUTO",
    )
    result = bpy.ops.export_scene.gltf(**kwargs)
    if "FINISHED" not in result:
        raise RuntimeError("glTF export failed: " + repr(result))
    return path


# ------------------------------------------------------------------- recipe
def run_recipe(recipe):
    """Execute a recipe dictionary. Returns a small report for the caller."""
    steps = recipe.get("steps") or []
    report = {"name": recipe.get("name", ""), "steps": [], "meshes": 0}

    for step in steps:
        op = step.get("op")
        if op == "reset":
            reset_scene()
            report["steps"].append("reset")
        elif op == "import":
            imported = import_glb(step["path"])
            report["steps"].append("import:%d" % len(imported))
        elif op == "prepare":
            count = prepare_all(
                bevel_width=float(step.get("bevel_width", 0.004)),
                bevel_segments=int(step.get("bevel_segments", 2)),
                angle_deg=float(step.get("angle_deg", 35.0)),
                smooth_angle=float(step.get("smooth_angle", 40.0)),
                harden_normals=bool(step.get("harden_normals", True)),
                weld_distance=float(step.get("weld_distance", 1e-5)),
            )
            report["steps"].append("prepare:%d" % count)
        elif op == "material":
            count = author_materials(
                match=step.get("match", "*"),
                base_color=step.get("base_color"),
                roughness=step.get("roughness"),
                metallic=step.get("metallic"),
                albedo=step.get("albedo"),
                normal=step.get("normal"),
                roughness_map=step.get("roughness_map"),
                metallic_map=step.get("metallic_map"),
            )
            report["steps"].append("material:%d" % count)
        elif op == "export":
            export_glb(step["path"], selected_only=bool(step.get("selected_only", False)))
            report["steps"].append("export:" + step["path"])
        else:
            raise ValueError("unknown recipe step: " + repr(op))

    report["meshes"] = len(mesh_objects())
    return report


# ------------------------------------------------------------------ operators
class AIROOM_OT_prepare(bpy.types.Operator):
    """Bevel hard edges and rebuild weighted normals on every mesh"""
    bl_idname = "airoom.prepare_mesh"
    bl_label = "Prepare meshes"
    bl_options = {"REGISTER", "UNDO"}

    bevel_width: bpy.props.FloatProperty(name="Bevel width (m)", default=0.004, min=0.0, max=0.2)
    bevel_segments: bpy.props.IntProperty(name="Segments", default=2, min=1, max=8)
    angle_deg: bpy.props.FloatProperty(name="Bevel angle", default=35.0, min=1.0, max=89.0)
    smooth_angle: bpy.props.FloatProperty(name="Smooth angle", default=40.0, min=0.0, max=180.0)

    def execute(self, context):
        count = prepare_all(
            bevel_width=self.bevel_width,
            bevel_segments=self.bevel_segments,
            angle_deg=self.angle_deg,
            smooth_angle=self.smooth_angle,
        )
        self.report({"INFO"}, "Prepared %d meshes" % count)
        return {"FINISHED"}


class AIROOM_OT_export(bpy.types.Operator):
    """Export the scene as a package-ready GLB"""
    bl_idname = "airoom.export_glb"
    bl_label = "Export GLB"
    bl_options = {"REGISTER"}

    filepath: bpy.props.StringProperty(subtype="FILE_PATH")
    selected_only: bpy.props.BoolProperty(name="Selected only", default=False)

    def invoke(self, context, event):
        context.window_manager.fileselect_add(self)
        return {"RUNNING_MODAL"}

    def execute(self, context):
        export_glb(self.filepath, selected_only=self.selected_only)
        self.report({"INFO"}, "Exported " + self.filepath)
        return {"FINISHED"}


class AIROOM_PT_panel(bpy.types.Panel):
    bl_label = "AI Room Asset Kit"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "AI Room"

    def draw(self, context):
        layout = self.layout
        layout.operator("import_scene.gltf", text="Import GLB")
        layout.separator()
        box = layout.box()
        box.label(text="Geometry")
        box.operator("airoom.prepare_mesh", text="Bevel + weighted normals")
        layout.separator()
        layout.operator("airoom.export_glb", text="Export GLB")


_CLASSES = (AIROOM_OT_prepare, AIROOM_OT_export, AIROOM_PT_panel)


def register():
    for cls in _CLASSES:
        bpy.utils.register_class(cls)


def unregister():
    for cls in reversed(_CLASSES):
        bpy.utils.unregister_class(cls)


if __name__ == "__main__":
    register()
