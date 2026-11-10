"""Headless AIRoom asset recipe runner.

Usage:
    blender -b --factory-startup --python tools/blender/run_recipe.py -- recipe.json

The runner imports the add-on from this checkout (not from Blender's user
extensions), so CI and authors always run the same revision as the repository.
"""

import json
import os
import sys
import traceback

import bpy

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)

import airoom_assetkit  # noqa: E402


def _argv():
    if "--" not in sys.argv:
        return []
    return sys.argv[sys.argv.index("--") + 1:]


PATH_KEYS = ("path", "albedo", "normal", "roughness_map", "metallic_map")


def _resolve_paths(recipe, base_dir):
    """Resolve recipe-relative paths so a recipe folder can be moved as a unit."""
    for step in recipe.get("steps") or []:
        for key in PATH_KEYS:
            value = step.get(key)
            if value and not os.path.isabs(value):
                step[key] = os.path.normpath(os.path.join(base_dir, value))
    return recipe


def main():
    args = _argv()
    if len(args) != 1:
        print("RECIPE_ERROR expected exactly one recipe path", file=sys.stderr)
        sys.exit(2)

    recipe_path = os.path.abspath(args[0])
    with open(recipe_path, "r", encoding="utf-8") as handle:
        recipe = _resolve_paths(json.load(handle), os.path.dirname(recipe_path))

    try:
        airoom_assetkit.register()
        report = airoom_assetkit.run_recipe(recipe)
    except Exception as exc:
        traceback.print_exc()
        print("RECIPE_ERROR " + str(exc), file=sys.stderr)
        sys.exit(1)

    print("RECIPE_OK " + json.dumps(report, ensure_ascii=False))


if __name__ == "__main__":
    main()
