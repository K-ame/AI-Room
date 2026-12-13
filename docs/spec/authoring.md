# Agent Authoring and End-to-End Pipeline Interface Specification (v0.1, normative specification)

Executable specifications: the `E-AI-*` tests in `tests/AIRoom.Tests/AuthoringTests.cs` and the `E-CLI-*` tests in `tests/AIRoom.Tests/CliPipelineTests.cs`. Implementation: `src/AIRoom.Editing/Authoring/` (plans and executor) and `src/AIRoom.Edit/` (the `airoom-edit` CLI). See ADR-0025 for decision background.

This document describes the **edit-time agent authoring interface**: an external agent edits projects like an author and can complete the entire acceptance chain of export, install, and launch playback. It and the runtime agent interface (`room_observe` / `room_plan` / `room_log`, ADR-0003) are two separate permission sets: the runtime agent lives in the room, while the authoring interface lets an external agent edit the project like an author. The two share no endpoints, tokens, or processes.

## 1. Boundaries

- **Command layer only.** Every plan operation maps to an existing `IEditCommand` / `ISceneCommand` / `IProjectCommand`. The executor does not modify DTO fields directly, and a plan cannot express "writing JSON directly".
- **Pure data.** A plan is JSON and contains no scripts, path globs, network addresses, or LLM prompts. The CLI does not access the network, does not read Host tokens, and does not call any model.
- **Only two documents are modified.** A plan can only affect `room.airoom.json` and `scene.airoom.json` (plus the room file named by `manifest.airoom.json`). The manifest, asset files, and other data under `.airoom-editor/` are not written.
- **Assets are read-only.** A plan can reference models, VRM files, audio, and clip ids that already exist in the project, but cannot import, delete, or move files. Filesystem operations are handled by the author or a separate import flow.
- **Export, install, and play are file/process operations.** `export` only reads the project and writes a package file; `install` copies the package into the local library; `play` starts the local Host and Unity Player. None of the three changes room document semantics or bypasses the command layer and package validation.
- **Playback does not read tokens.** `play` only passes the `--token-file` path to the Host and Player; the token file is created and held by the Host on first start, and the CLI never reads its contents.

## 2. CLI

```
airoom-edit ops
airoom-edit apply --project <dir> --plan <file> [--dry-run] [--allow-invalid]
airoom-edit export --project <dir> --out <file|dir>
airoom-edit install <package> [--library <dir>]
airoom-edit play <id> [--version <v>] [--library <dir>]
                 [--surface window|pet|wallpaper] [--seconds <n>] [--ready-delay <s>]
                 [--language <lang>] [--host <exe>] [--player <exe>]
airoom-edit play --package <dir> [other options as above]
```

- `ops`: outputs the operation vocabulary as JSON (each operation's name, description, and required fields). This is the single machine-readable source, sharing the same table as the executor.
- `apply`: reads the plan, opens the project, executes it, and (by default) writes it to disk.
  - `--dry-run`: performs the full execution and validation but writes no files; in the result, `dry_run` is true and `wrote` is empty.
  - `--allow-invalid`: allows the plan to still be written to disk after **introducing new** validation errors. Use only for author debugging; agents should not use it.
- `export`: generates a deterministic `.airoom` from the project per `package-format.md`. If `--out` is an existing directory, writes `<id>-<version>.airoom`; creates missing parent directories. Before generation, it checks `settings.airoom.json`, the room, the scene, and performance clips in sequence; if any check fails, no package file is written.
- `install`: validates the `.airoom` and installs it into the local library, by default `%LOCALAPPDATA%\AIRoom\library` (the same as the Shell); `--library` overrides it. If the same id + version already exists, returns `already_installed` and does not overwrite.
- `play`: launches the same Host + Unity Player as the Shell, either from the library (`<id>` with optional `--version`) or from an uncompressed package directory (`--package`).
  - `--seconds <n>`: starts timing after READY and finishes and returns when the time elapses, for automated agent acceptance; when omitted, waits for the Player to exit or Ctrl+C.
  - `--ready-delay <s>`: the number of seconds the Player must stay alive before READY is determined (default 2).
  - `--surface` defaults to `window`; when `--language` is omitted, it follows the system; `--host` / `--player` override executable lookup.
  - The Player's console output is forwarded to the CLI's standard error (with a `player:` prefix); Unity's own log still goes to `-logFile`. The CLI's standard output therefore always contains only the result JSON.
- Standard output contains exactly one JSON object; diagnostics go to standard error. Standard output is encoded as UTF-8.
- Exit codes: `0` success (including dry-run and play that ends on time); `1` the plan, project, or package was rejected (`ok` is false in the result); `2` usage error (unknown subcommand/option, missing required argument).

## 3. Plan Format

```json
{
  "schema": "airoom.edit-plan/0.1",
  "description": "optional human note",
  "operations": [
    { "op": "add_zone", "zone": { "id": "reading", "label": "Reading corner" } },
    { "op": "add_object", "object": { "id": "lamp", "type": "lamp", "zone": "reading" } },
    { "op": "set_object_zone", "object_id": "lamp", "zone_id": "reading" }
  ]
}
```

- `schema` is required and must equal `airoom.edit-plan/0.1` verbatim; missing → `invalid_plan`, mismatch → `unsupported_schema`.
- `operations` must contain at least one entry (`empty_plan`).
- Field names use snake_case, consistent with project files; payloads reuse Core's DTOs directly (`ZoneDef`, `ObjectDef`, `AnchorDef`, `AffordanceDef`, `CameraDef`, `StartDef`, `SceneInstance`, `SceneLight`, `SceneEnvironment`, `AmbientAudioDef`, `EffectAudioDef`, `PerformanceDef`, `CueDef`, `MaterialOverrideDef`).
- Fields not listed are ignored; unknown `op` → `unknown_op`; missing required field → `missing_field` (the message includes the field name).
- **Optional fields and "clearing"**: omitting `camera_id` on `remove_camera` means removing the primary camera; omitting `zone_id` on `set_object_zone` means clearing the object's zone; omitting/leaving empty `node_id` on `set_object_node` means unbinding; omitting/leaving empty `parent_id` on `reparent` means moving to the root; `role` on `set_camera_role` is required but may be an empty string (clearing the role).
- **Instance default transforms**: when `instance` in `add_instance` / `add_object_with_instance` omits `pos`, `rot_euler_deg`, or `scale`, the authoring layer fills in `[0,0,0]`, `[0,0,0]`, `[1,1,1]` before handing it to the command layer (the command layer itself requires all three).

## 4. Operation Vocabulary

| `op` | Required fields | Mapped command | Description |
| --- | --- | --- | --- |
| `add_zone` | `zone` | `AddZone` | Appends a zone |
| `remove_zone` | `id` | `RemoveZone` | Deletes an unreferenced zone |
| `add_object` | `object` | `AddObject` | Appends an object without binding a scene instance |
| `remove_object` | `id` | `RemoveObject` | Deletes an unreferenced object |
| `add_object_with_instance` | `object`, `instance` | `AddObjectWithInstance` | Adds an object and an instance atomically in one step; `object.node` is set to the instance id when not written; the instance may omit transforms |
| `rename_id` | `kind`, `id`, `new_id` | `RenameId` | `kind` is `zone` or `object`; rewrites all references accordingly |
| `set_object_zone` | `object_id` | `SetObjectZone` | `zone_id` is optional |
| `add_anchor` | `object_id`, `anchor` | `AddAnchor` | Appends an anchor |
| `set_anchor` | `object_id`, `anchor` | `SetAnchor` | Replaces the anchor in place by id |
| `remove_anchor` | `object_id`, `anchor_id` | `RemoveAnchor` | Deletes an unreferenced anchor |
| `move_anchor` | `object_id`, `anchor_id`, `pos` | `MoveAnchor` | `pos` is three floats |
| `set_affordance` | `object_id`, `affordance` | `SetAffordance` | Appends or replaces in place by verb |
| `remove_affordance` | `object_id`, `verb` | `RemoveAffordance` | Deletes an affordance |
| `set_state_definition` | `object_id`, `key`, `values` | `SetStateDefinition` | Defines the allowed values of a state |
| `set_initial_state` | `object_id`, `key`, `value` | `SetInitialState` | Sets the initial state |
| `set_camera` | `camera` | `SetCamera` | Adds or replaces a camera by id |
| `remove_camera` | None | `RemoveCamera` | `camera_id` is optional; when omitted, removes the primary camera |
| `set_start` | `start` | `SetStart` | Sets the start point |
| `add_instance` | `instance` | `AddInstance` | Appends a scene instance; the instance may omit transforms |
| `remove_instance` | `id` | `RemoveInstance` | Deletes an unreferenced instance |
| `set_transform` | `id`, `pos`, `rot_euler_deg`, `scale` | `SetTransform` | Each of the three arrays contains three floats |
| `set_visible` | `id`, `visible` | `SetVisible` | `visible` is a boolean |
| `set_instance_role` | `id`, `role` | `SetInstanceRole` | `room_shell`, `floor`, or an empty string to clear |
| `set_object_node` | `object_id` | `SetObjectNode` | `node_id` is optional; empty means unbind |
| `reparent` | `id` | `Reparent` | `parent_id` is optional; empty means root |
| `set_material_override` | `id`, `material_overrides` | `SetMaterialOverride` | Replaces material overrides wholesale |
| `add_light` | `light` | `AddLight` | Appends a light |
| `set_light` | `light` | `SetLight` | Replaces the light in place by id |
| `remove_light` | `id` | `RemoveLight` | Deletes a light |
| `set_environment` | `environment` | `SetEnvironment` | Replaces the environment wholesale |
| `add_audio` | None (see below) | `AddAudio` | Exactly **one** of `ambient` and `effect` must be given |
| `update_audio` | `id` | `UpdateAudio` | Exactly **one** of `ambient` and `effect` must be given; the id cannot be changed |
| `remove_audio` | `id` | `RemoveAudio` | Deletes an ambient sound or sound effect |
| `set_performance` | `performance` | `SetPerformance` | Adds or replaces in place by id |
| `remove_performance` | `id` | `RemovePerformance` | Deletes a performance |
| `rename_clip` | `id`, `new_id` | `RenameClip` | Rewrites all clip references in the performance layer |
| `set_camera_role` | `camera_id`, `role` | `SetCameraRole` | `role` may be an empty string to clear it |
| `add_cue` | `cue` | `AddCue` | Appends a camera cue |
| `set_cue` | `cue` | `SetCue` | Replaces in place by id, preserving declaration order |
| `remove_cue` | `id` | `RemoveCue` | Deletes a cue |

Command preconditions, error reason codes, and undo semantics are inherited entirely from `editor-model.md` §2 and `audio.md` §4: for example, a duplicate id is `duplicate_id`, an unresolved reference is `referenced`, and a missing target is `unknown_target`.

## 5. Atomicity, Validation, and Failure

- **Sequential execution.** Operations execute in array order; each operation sees the result of the previous one.
- **All-or-nothing failure.** If any operation throws `EditException` → the entire plan fails (`error: op_failed`); the executor discards the working copy, the input room and scene remain unchanged, and the CLI writes no files. The result's `operations[]` retains the failed entry with its `reason` and `message`.
- **Validation gate.** After all operations succeed, run `ProjectDocument.Validate()` on the result:
  - Compute the baseline validation before execution;
  - The plan must not **introduce new** errors. `room_problems` are compared as strings, and `scene_issues` by `(code, path, message, severity)`;
  - If new errors exist and `--allow-invalid` was not given → fail (`error: invalid_result`) without writing files;
  - Warnings and pre-existing errors are only reported and do not block.
- **Inputs unchanged.** The executor always works on a deep copy from `RoomCloner.Room` / `SceneCloner.Scene`; even on failure, the DTOs passed in by the caller are not modified.

## 6. Writing to Disk

- On success and when not a dry run, the room and scene pass through `RoomCanonicalizer.Normalize` / `SceneCanonicalizer.Normalize` respectively, then are serialized per `json-conventions.md`: snake_case, two-space indentation, LF, nulls omitted.
- The serialized text is compared byte-for-byte with the existing text on disk; if identical, that file is skipped (not listed in `wrote`).
- Temporary files are first created for every file that needs writing; then they are atomically replaced in sequence. If the second replacement fails, the first is restored from the original text and `error: write_failed` is returned.
- The manifest is not written, other files under `.airoom-editor/` are not written, and no files are deleted.
- The room path comes from `entry.room` in `manifest.airoom.json` (`room.airoom.json` when missing); the scene is always `scene.airoom.json`, created with the default environment when missing.

## 7. Concurrency Lock

- Lock file: `<project>/.airoom-editor/session.lock`.
- After the editor opens a project, and throughout `airoom-edit apply`, the lock is held via a `FileStream` (`FileMode.OpenOrCreate`, `FileAccess.ReadWrite`, `FileShare.None`).
- If the lock cannot be acquired → the CLI returns `project_locked`; the editor shows `editor.project.locked` and gives up opening.
- **The lock file is never deleted.** Closing only releases the file handle. A leftover empty file does not block later sessions (the basis for the check is the handle, not the file's existence).
- `export` only reads the project and does not take this lock, so it can export even while the editor has the project open; `install` and `play` do not touch the project directory.
- The lock only guarantees mutual exclusion for the same path on the local machine; network filesystems such as NFS/SMB are not strongly guaranteed.

## 8. Result Format

Success (`ok: true`):

```json
{
  "schema": "airoom.edit-plan/0.1",
  "ok": true,
  "dry_run": false,
  "applied": 2,
  "operations": [
    { "index": 0, "op": "add_zone", "ok": true },
    { "index": 1, "op": "add_object", "ok": true }
  ],
  "validation": {
    "room_problems": [],
    "room_warnings": [],
    "scene_issues": [],
    "has_errors": false,
    "has_warnings": false
  },
  "wrote": ["room.airoom.json", "scene.airoom.json"]
}
```

Failure (`ok: false`) contains at least `error` and `message`; if the failure occurred on a particular operation, that operation in `operations` carries `ok: false`, `reason`, and `message`.

Error code summary:

| Error code | Meaning |
| --- | --- |
| `invalid_plan` | The plan is null, `schema` is missing, or the room/scene input is null |
| `unsupported_schema` | `schema` is not `airoom.edit-plan/0.1` |
| `empty_plan` | `operations` is empty |
| `unknown_op` | `op` is not in the vocabulary |
| `missing_field` | A required field is missing (the message includes the field name) |
| `op_failed` | An operation was rejected by a command (see that operation's `reason` for details) |
| `invalid_result` | The result introduced new validation errors and this was not allowed |
| `internal_error` | The executor itself threw; the CLI writes no files |
| `invalid_json` | The plan file is not valid JSON |
| `plan_missing` | The plan file does not exist/is unreadable |
| `project_missing` | The project directory does not exist |
| `project_locked` | The editor or another authoring session holds the lock |
| `manifest_invalid` | The manifest exists but cannot be parsed |
| `room_missing` / `room_invalid` | The room file is missing or cannot be parsed |
| `write_failed` | Writing to disk failed; the room file was restored on a best-effort basis |
| `usage` | Unknown subcommand/option or missing required argument |

### 8.1 export / install / play Results

The three commands each have an independent schema; on success all carry `ok: true`, and on failure they carry at least `error` and `message`.

Successful `export`:

```json
{
  "schema": "airoom.edit-export/0.1",
  "ok": true,
  "path": "C:\\out\\studio_01-1.0.0.airoom",
  "bytes": 123456,
  "id": "studio_01",
  "version": "1.0.0",
  "title": "Example room",
  "warnings": [],
  "issues": []
}
```

Successful `install`:

```json
{
  "schema": "airoom.edit-install/0.1",
  "ok": true,
  "id": "studio_01",
  "version": "1.0.0",
  "title": "Example room",
  "path": "C:\\Users\\<user>\\AppData\\Local\\AIRoom\\library\\studio_01\\1.0.0",
  "issues": []
}
```

Successful `play` (here, ending when `--seconds` elapses):

```json
{
  "schema": "airoom.edit-play/0.1",
  "ok": true,
  "ready": true,
  "surface": "window",
  "package": "C:\\Users\\<user>\\AppData\\Local\\AIRoom\\library\\studio_01\\1.0.0",
  "title": "Example room",
  "host_url": "http://127.0.0.1:54321",
  "state_path": "C:\\Users\\<user>\\AppData\\Local\\AIRoom\\state\\studio_01.json",
  "logs": { "host": "...host.log", "player": "...player.log" },
  "seconds": 10,
  "stopped": "duration",
  "player_exit_code": null,
  "relaunches": 0,
  "warnings": []
}
```

- `stopped`: `duration` (`--seconds` elapsed), `signal` (Ctrl+C), or `player_exit` (the Player exited normally); null if the session failed.
- `relaunches`: the number of times the Player was restarted with exit code 3 after the wallpaper surface was lost (at most 3); after a restart, `surface` becomes `wallpaper`.
- `issues[]`: `{ code, path, message }`; `export` retains reasons from the settings/room/scene/clip/packaging stages; `install` retains package validation reason codes.

Additional error codes:

| Error code | Meaning |
| --- | --- |
| `manifest_missing` | Export requires the project to have `manifest.airoom.json` |
| `invalid_output` | `--out` cannot be resolved, or the parent directory cannot be created |
| `settings_invalid` | `settings.airoom.json` has errors |
| `room_invalid` / `scene_invalid` | Room or scene validation failed before export |
| `clip_preflight_failed` | A clip referenced by a performance cannot be resolved |
| `export_failed` | Packaging, distribution validation, or writing the package failed |
| `package_missing` | The package file or package directory to install/play does not exist |
| `package_invalid` | The package directory lacks a manifest, or `entry.room` escapes the package/is missing |
| `package_unreadable` | The file is not a readable `.airoom` |
| `already_installed` | The same id + version is already in the library |
| `not_installed` | The specified id/version is not in the library |
| `install_failed` | Installing or updating `index.json` failed |
| `playback_unavailable` | Host/Player executables cannot be found, or the platform is not Windows |
| `host_failed` / `host_exited` | The Host did not report a listening address within 15 seconds/exited while running |
| `player_failed` / `player_exited` | The Player failed to start/exited with a non-zero code |
| `interrupted` | Ctrl+C interrupted the wait for READY |
| `internal_error` | The CLI itself threw |

`install` also passes through the package validation reason codes from `package-format.md` §6 (for example, `hash_mismatch`, `unsafe_path`, `redistribution_forbidden`); details are in `issues[]`. `play`'s `package_invalid` also covers an unparseable package manifest.

## 9. Security and Permissions

- The authoring interface is **explicitly authorized**: the caller must be able to run local commands and know the project path; there is no resident listener, no remote entry point, and no token.
- Plan files are treated as **untrusted input**: the executor reads fields only according to the vocabulary, and every payload first passes the command preconditions and `RoomValidator` / `SceneValidator`; out-of-range values, duplicates, and dangling references are all rejected.
- A plan cannot express path traversal, arbitrary file writes, process launches, or network access.
- The CLI does not read `airoom.token`, does not read secrets from settings, does not call models, and does not access the network.
- `export` / `install` / `play` return absolute paths outside the project in their results (package, library directory, state, and logs); this is necessary for the agent to continue operating; they do not contain token contents. `play` launches local processes and writes Host/Player output to log files.
- `export` only reads the project and does not take `session.lock`, so it can export while the editor is open; it reads the content currently written to disk for each file. When consistency with the editor's in-memory state is needed, have the editor save first.

## 10. Acceptance

- `--strict --filter E-AI-` and `--filter E-CLI-` pass.
- `airoom-edit ops` outputs 40 operations. Pass `--op <operation>` for the nested input schema.
- Manual: `apply` a plan containing 3 operations to a temporary project → files change and the result is `ok`; `--dry-run` does not modify files; `apply` while the editor has the project open → `project_locked`; the editor itself opening a locked project → shows "The project is already open elsewhere".
- Manual: `export` → `install` → `play --seconds 10`; the result has `ready` true and `stopped` `duration`, exit code 0; no UI interaction is needed throughout.
