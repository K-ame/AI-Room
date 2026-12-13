# AI Room Asset Kit (Blender)

The Blender half of the AI Room asset pipeline. It turns source meshes into
package-ready GLBs with real bevels, angle-aware normals, and PBR materials that
the player can convert to the toon look at runtime.

Both the UI panel and the headless runner call the same functions, so an asset
prepared by hand in Blender and one prepared by CI cannot drift apart.

## Requirements

- Blender 4.5 LTS (tested with 4.5.9). Blender 4.2+ should work; the add-on uses
  `shade_smooth_by_angle` from 4.1+.
- No third-party Python packages. `bmesh`, `bpy`, and the bundled glTF add-on are
  enough.

## Install as a Blender extension

Build the extension zip from the repository root:

```bash
blender --command extension build \
  --source-dir tools/blender/airoom_assetkit \
  --output-dir tools/blender/dist
```

Install and enable it once:

```bash
blender --command extension install-file \
  --repo user_default \
  --enable tools/blender/dist/airoom_assetkit-0.1.0.zip
```

If `--enable` does not persist on your Blender build, enable it in
`Edit > Preferences > Get Extensions > User Default` or run:

```bash
blender -b --python-expr "import bpy; bpy.ops.preferences.addon_enable(module='bl_ext.user_default.airoom_assetkit'); bpy.ops.wm.save_userpref()"
```

The panel lives in `View3D > Sidebar > AI Room`.

## Headless recipes

A recipe is a JSON list of steps. Paths are resolved relative to the recipe file,
so a recipe folder can be moved as a unit.

```json
{
  "name": "desk",
  "steps": [
    { "op": "reset" },
    { "op": "import", "path": "assets/desk.glb" },
    { "op": "prepare", "bevel_width": 0.003, "bevel_segments": 2, "angle_deg": 35, "smooth_angle": 40 },
    { "op": "material", "match": "*", "roughness": 0.72, "metallic": 0.0 },
    { "op": "export", "path": "out/desk.glb" }
  ]
}
```

Run it:

```bash
blender -b --factory-startup --python tools/blender/run_recipe.py -- path/to/recipe.json
```

The runner prints `RECIPE_OK {...}` on success and exits non-zero with
`RECIPE_ERROR ...` on failure.

### Steps

| `op` | Fields | Behavior |
| --- | --- | --- |
| `reset` | none | Clears the scene and unused datablocks. |
| `import` | `path` | Imports a GLB/glTF and applies object scale. |
| `prepare` | `bevel_width` (m), `bevel_segments`, `angle_deg`, `smooth_angle`, `harden_normals`, `weld_distance` | Welds split vertices, bevels hard edges, smooth-shades by angle, applies weighted normals. |
| `material` | `match`, `base_color`, `roughness`, `metallic`, `albedo`, `normal`, `roughness_map`, `metallic_map` | Updates Principled BSDF materials. `match` is a case-insensitive substring; `*` matches every used material. |
| `export` | `path`, `selected_only` | Exports GLB, +Y up, embedded textures. |

### Batch

`reset` clears the scene, so one recipe can process several assets:

```json
{
  "steps": [
    { "op": "reset" },
    { "op": "import", "path": "assets/desk.glb" },
    { "op": "prepare", "bevel_width": 0.003 },
    { "op": "export", "path": "out/desk.glb" },

    { "op": "reset" },
    { "op": "import", "path": "assets/sofa.glb" },
    { "op": "prepare", "bevel_width": 0.006 },
    { "op": "export", "path": "out/sofa.glb" }
  ]
}
```

## Why the weld step exists

`glbkit`-style exporters write every face with its own four vertices. That mesh
has no shared edges, so a Bevel modifier finds nothing to bevel and silently
leaves the box flat. `prepare` merges vertices within `weld_distance` (default
`1e-5 m`) before beveling. On the demo assets this changed the desk from 264 to
2376 triangles while preserving its bounds exactly.

Use small bevels relative to the object: 3-6 mm for furniture, 5-10 mm for walls
and trim. The operator clamps overlap so thin shelves do not fold.

## Contract with AI Room

- Units are metres; export is +Y up, matching the scene schema.
- Materials stay Principled BSDF; the glTF exporter writes standard PBR.
- Textures are embedded in the GLB.
- The package keeps its `assets/*.glb` layout; no runtime change is needed to
  consume a processed asset.

To integrate the kit into a larger authoring flow, call `run_recipe.py` from the
pipeline instead of reimplementing the steps. The recipe format is the stable
interface; the Blender UI is a convenience on top of it.
