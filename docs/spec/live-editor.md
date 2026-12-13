# Authoring inside an open editor

The open window owns its ProjectDocument, including unsaved changes. An external author can inspect a snapshot and execute a declarative edit plan. The existing AuthoringExecutor validates the complete plan on a copy. No project files are opened for writing by the assistant.

Each proposal is bound to the open document and its revision. Executing a command, undo, redo or a change to available assets invalidates that revision. Saving alone does not change content. The preview and the private validated copy are independent. An external author applies the validated result directly without a modal prompt. An optional dry run returns a separate preview. Applying changes both the room and the scene in one undo step and emits one document change. Rejected, stale and discarded plans leave both history stacks intact. Save and export are independent commands in the same session.

The resident and the authoring assistant have different authorities. The resident observes a running world and chooses available actions. The authoring assistant works on editable project data. Neither can promote a proposed edit to a published package.

## New projects

`airoom-edit create --project <new-directory> --id <package-id> --title <title> [--author <name>]` creates an empty project with an editable main camera, ambient lighting and an assets folder. Publish the directory only after all definitions have been written. Never overwrite a pre-existing project. Use NOASSERTION as the initial license identifier until the author specifies terms. No sample identity, assets or distribution rights are inherited.

## Live commands

Every response names the open session revision, dirty bit, undo and redo availability and selection key. Inspect reads the in-memory room, scene, asset inventory and validation. Catalog returns the same operation vocabulary as the offline CLI. Apply, undo, redo, import, model creation, avatar changes, credits, save, export and close require the current revision. Apply takes an edit plan with up to 512 operations. Dry runs never mutate history. Stale writers must inspect again. Select and capture address the editor surface. Closing with unsaved work is refused.

Rehearse runs a private snapshot through World using a manual clock, returning the actual allowable targets, contact checkpoints and outcome. Omit the verb and target for automatic selection or name a specific activity or prop. No effect can reach the editor's initial state.

An explicit work or rest request runs the goal to completion. For a look or drink, add `"sample_ms":100` to receive the trajectory as well as the exact contact times. Valid intervals range from 20 to 1000 ms. Optional `"rig":{"upper_arm_m":0.30,"forearm_m":0.28}` changes the simulated body for one call. An unavailable choice returns `action_unavailable` and the same `result.before.targets` diagnostics. Check `after.last_action.outcome` for missed contacts. A valid simulation can still expose a failed action.

## Local connection

Use `airoom-edit live --project <dir> inspect` for an open session. Pass `--request -` to read a JSON argument object on standard input or name a file. The action is the positional command. Pass `--revision` or include revision in the object, never both. Standard output is one JSON response. A failed response exits 1.

The editor listens on a current-user named pipe derived from the full project path. Each connection exchanges one length-prefixed UTF-8 request and one response, capped at 2 MiB and 16 MiB respectively. There is no network listener. Clients must inspect after a disconnect or timeout before retrying a mutation.

## WPF session

Launch `airoom.exe --ai-project <path>` to open the editor directly with authoring enabled. A normally opened window remains disconnected until its AI toggle is enabled. The toggle allows local clients running as the same user to edit, save and export the current project. Switching it off or closing the window disconnects the endpoint. There is no interaction prompt per operation. `--offscreen --data-dir <private-path>` is used by Windows smoke tests.

Select takes a selection string such as `inst:node`, `obj:item`, `anchor:owner/seat`, `cam:id`, `zone:id`, `light:id`, `cue:id`, `perf:id` or `env`, plus optional focus. Capture takes an optional camera id and produces a 960 × 540 PNG layout preview. It uses the current document without changing the user's view. Import takes a supported base file name in `.airoom-editor/inbox`, never overwrites existing assets and refreshes the asset catalog. Asset files are outside the document undo stack.

Save uses the same canonical project files as the manual editor. Export saves if dirty, checks project, clip and setting validity, then writes a unique package under `.airoom-editor/exports`. Captures, exports and inbox contents stay out of the package. Close requires the latest revision and a clean document.

Captures list the submitted `mesh_instances` and `proxy_instances` by scene id. A proxy is an approximate editing volume. Hidden branches and the selected camera rig are omitted. Objects outside the camera frustum or behind other objects can still appear in the lists. At most 750,000 triangles and 4,096 mesh parts are loaded per preview. The desktop viewport uses the same geometry and material overrides.

## External AI over stdio

Calling `editor_catalog` with no arguments lists the operations. Pass `{"op":"add_object_with_instance"}` for the input schema and usage notes of one operation. The same lookup works offline with `airoom-edit ops --op add_object_with_instance`. A schema describes the shape of an operation. Use `editor_apply` with `dry_run` to check semantic constraints against the open document.

Start `airoom-mcp --editor <project-directory> --shell <path-to-airoom.exe>`. This profile exposes only editor tools. It accepts both the repository's discovery handshake and clients that begin with initialize. The original resident mode is unchanged. Omit --shell to attach only. With --shell, editor_inspect starts the editor if needed. The configured executable and project cannot be changed through tool arguments. Use --offscreen for unattended tests.

Start a new project with editor_create, then call editor_inspect and editor_catalog. Stage external models in the project's .airoom-editor/inbox directory and use editor_import. Build an edit plan from the catalog. Submit editor_apply with the revision from the latest response. Use editor_select, editor_capture, editor_validate and editor_rehearse to inspect your work. Correct issues with subsequent edits. Finish with editor_save or editor_export. A capture returns a local path and, for images up to 2 MiB, a PNG content block. Supply an optional integer width (128–3840) and height (72–2160). A single dimension preserves 16∶9. The default is 960 × 540. Embedded PNG and JPEG base colour maps and unlit materials are supported. editor_undo, editor_redo and editor_close control the current window.

Use `editor_asset` (CLI action `asset`) with the imported project-relative `asset` path and optional `node`. The result lists active scene node paths and subtree triangle counts. When readable geometry is available it includes local `bounds.min` and `bounds.max` XYZ arrays in metres. A selected subtree starts at that node's own transform, with the same X reflection as the layout view. Missing bounds indicate that the selection has no readable mesh. Check the returned node list and any `issue` before placing the model.

The static layout reader handles GLB 2.0 and embedded base64 glTF triangle meshes up to 32 MiB per file, 250,000 distinct positions and 500,000 placed triangles per asset. It reads base colour factors. It does not fetch external buffers or apply textures, skins, morph animation or runtime shading. Sparse and compressed geometry can require a separate preview mesh.

### Using an external asset library

Run `airoom-mcp --editor <project> --shell <airoom.exe> --asset-root <directory>` to make one local folder available to the author. Call `editor_sources {}` to list folders and importable files. Each page has at most 100 entries. Pass a returned `folder` path and optional `offset` from `next_offset` to continue. For one file use `editor_sources {"source":"Actors/Aoi.vrm"}` to check the size and VRM header before it enters a project.

Pass `{"revision":"<current>","source":"Actors/Aoi.vrm","asset":"actor.vrm"}` to `editor_import`. Omitting `asset` preserves the original file name. The server confines source paths to the configured directory, rejects linked paths, and removes its temporary inbox file after the call. Without a configured root the server only accepts files already staged in the project inbox. The CLI can import a file directly from an explicit path.

```powershell
airoom-edit live --project $project import --source 'D:\Models\Actor 01.vrm' --revision $revision
```

### Importing and selecting a character

Import a VRM 0.x or 1.0 file using `editor_import`. The importer reads the GLB JSON header (up to 16 MiB) before committing the binary and metadata. Use `editor_avatar {}` or the `result.avatars` field of inspect or validate to read all registered models and the active path. `editor_asset` on a VRM returns the recorded license, the source header, unique in-range human bone bindings and missing body points. If an embedded PNG or JPEG is available, the tool can also return its thumbnail. These diagnostics do not test mesh decoding or runtime skinning.

```json
{"asset":"assets/actor.vrm","revision":"<current>"}
```

Pass this request to `editor_avatar` to select a character. The editor moves that entry to the front of the manifest, matching playback order. The first available model is used, with `assets/avatar.vrm` as the legacy fallback. Selection survives reopening the project. It does not create a scene instance.

Check `avatars.has_issues` and each model's `issues` before exporting. All included models are checked, even inactive ones. If a required attribution is missing, pass the same fields with the latest revision to `editor_credits` to append the recorded name and authors to `CREDITS.md`. This preserves existing attribution and never changes permissions. An absent or false redistribution flag still blocks distribution. Package rejections include `error: "export_blocked"` and `result.issues`. File operations persist immediately outside document undo. The equivalent live CLI actions are `avatar`, `asset` and `credits`.

### Creating placeholders without a staging directory

`editor_model` (CLI action `model`) takes a revision, a new GLB file name such as `probe.glb` and one to 128 named parts. Each part takes a unique ASCII id, a shape (`box`, `cylinder` or `sphere`), a full XYZ size in metres and an sRGB colour. Optional `center` and `rot_euler_deg` are local to the model. Cylinders point up the Y axis. The geometry includes normals and a base material.

```json
{"asset":"probe.glb","revision":"<latest revision>","parts":[
  {"name":"sample","shape":"cylinder","size":[0.1,0.16,0.1],"center":[0,0.08,0],"color":"#CB8651"}
]}
```

The result is the project-relative path `assets/probe.glb`. Read the updated revision before placing it via `add_instance`. Omit the instance's node for the whole model or select a part by name. Creation follows the import rules, including no overwrite and no document undo for asset files. To keep the project untouched by a trial, use a scratch project.

Standard streams are UTF-8. The client running the server chooses the model. No model credentials are read by the editor protocol.
