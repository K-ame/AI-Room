# Project and Package Format Specification (v0.1, normative document)

Executable spec: the `P-*` tests in `tests/AIRoom.Tests`. Implementation: `src/AIRoom.Packaging`.
**Packages are untrusted input.** Every path, size, type, and piece of content from a package must pass through `PackageValidator` before use.

## 1. Terminology

| Concept | Meaning |
| --- | --- |
| Project | An editable folder on disk; edit mode reads and writes it. Mostly text, which is convenient for Git |
| Package | An immutable distribution unit exported from a project: a zip with the `.airoom` extension; its unpacked folder is called the "package folder" |
| Library | The directory of installed packages (see §9) |

## 2. File layout (identical for projects and packages; projects have one extra editor directory)

```
manifest.airoom.json     required
room.airoom.json         required when kind is room or bundle
body.airoom.json         required when kind is body or bundle (character capability declaration; may be refined in later versions)
scene.airoom.json        v0.2 target: required when kind is room or bundle; for scene composition see spec/scene-composition.md
clips.airoom.json        optional; runtime clip map generated on export (schema airoom.clips/1); absent from projects, the editor library keeps it in .airoom-editor/ (ADR-0024)
assets/...               glTF/GLB, VRM, textures, icons, and so on
assets/audio/...         audio (.ogg / .wav); rules in spec/audio.md
preview.png              optional thumbnail, ≤ 1 MiB; the cover in Home/library
settings.airoom.json     optional features and settings declared by the author; rules in spec/settings.md
LICENSE*  CREDITS.md     optional, text
.airoom-editor/          present only in projects: undo history, caches, editor settings. Must not be included in exports
```

## 3. Container

- A package is a zip. Entry names are UTF-8, and the path separator may only be `/`; no encryption; only store or deflate compression is allowed.
- On export: entries are written in ordinal path order; timestamps are fixed at 2000-01-01 00:00:00; this way identical content produces a byte-identical package (reproducible, and convenient for hashing and review).

## 4. manifest.airoom.json

```json
{
  "schema": "airoom.package/0.1",
  "id": "studio-01",
  "version": "1.0.0",
  "kind": "room",
  "title": "小工作室",
  "description": "",
  "author": { "name": "someone", "url": "" },
  "license": { "id": "CC-BY-4.0", "url": "" },
  "rating": "everyone",
  "tags": ["cozy", "night"],
  "requires": { "airoom": ">=0.1.0", "schemas": ["airoom.room/0.1"] },
  "entry": { "room": "room.airoom.json" },
  "files": [ { "path": "room.airoom.json", "sha256": "…", "size": 1234 } ],
  "models": [],
  "created": "2026-11-04T10:00:00Z",
  "generator": "airoom-editor/0.1.0"
}
```

| Field | Rule |
| --- | --- |
| `schema` | Must start with `airoom.package/` and have a supported major version (v0.1 supports only `airoom.package/0.1`) |
| `id` | Lowercase letters, digits, `.`, `_`, `-`, 1–64 characters, must not start or end with a symbol |
| `version` | Semantic version `MAJOR.MINOR.PATCH` (may carry a prerelease suffix) |
| `kind` | `room`, `body`, or `bundle` |
| `title` | Required, 1–80 characters |
| `license` | Required: `id` (an SPDX identifier or `custom`); when `custom`, `url` is required |
| `rating` | Required. v0.1 official builds accept only `everyone` (the "all-ages" stance of the ADR and README); the field is kept for future expansion |
| `requires.airoom` | Minimum compatible version; every room schema version in `requires.schemas` must be supported |
| `entry` | Points to a file inside the package; the entry required by kind must exist |
| `files` | Apart from `manifest.airoom.json` itself, **every file in the package** must be listed, with `sha256` (lowercase hex) and `size` |
| `models` | One item per VRM model, recording its license metadata (§7) |
| Unknown fields | Ignored on read (forward compatibility) |

v0.2-target `room` / `bundle` packages must also list `airoom.scene/0.1` in `requires.schemas`.

`settings.airoom.json` is not a manifest field but an optional content file inside the package; it does not change the rules for `entry` or `files`. A package that contains this file may list `airoom.settings/0.1` in `requires.schemas` to require an application that supports settings; when it is not listed, older versions that do not support the file ignore it. `preview.png` also serves as the Home/library cover; when it is missing, the application generates a placeholder image and no path outside the package is introduced.

## 5. File types

- **Allowed** (by extension, case-insensitive): `.json`, `.png`, `.jpg`, `.jpeg`, `.webp`, `.gltf`, `.glb`, `.bin`, `.vrm`, `.txt`, `.md`, `.ogg`, `.wav`.
- **Explicitly forbidden** (reason code `forbidden_type`): executables and scripts, including `.exe .dll .so .dylib .bat .cmd .sh .ps1 .py .js .ts .lua .cs .jar .msi .com .scr` and Unity-specific `.unity3d .assetbundle .unitypackage .asset .prefab .unity`.
- **Nested archives** (`.zip .7z .rar .tar .gz .airoom`): `nested_archive`.
- Other unknown extensions: `unknown_type`.
- `.bin` may only be referenced by a `.gltf` in the same package.
- `.ogg` must be Vorbis, and `.wav` must be uncompressed PCM; a single file ≤ 20 MiB, total audio per package ≤ 256 MiB, sample rate 44.1 kHz or 48 kHz. `PackageValidator` validates only by extension and size; codec details are checked by the import/playback side (`spec/audio.md`).

## 6. Validation rules (`PackageValidator`)

`PackageValidator.Validate(source, options)` returns a list of `PackageIssue` (`Code`, `Path`, `Message`); **only an empty list passes**; it must complete without extracting to disk, and it must not throw on any problem.

Default limits `PackageLimits`: package file ≤ 512 MiB; total size after extraction ≤ 1 GiB; single file ≤ 256 MiB; file count ≤ 5000; compression ratio (extracted/compressed) ≤ 100; path length ≤ 200; JSON file ≤ 5 MiB; preview image ≤ 1 MiB.

| Number | Rule | Reason code |
| --- | --- | --- |
| R-PKG-0 | The package itself must be readable as a zip (not corrupt, truncated, or not a zip at all). This is reported by `ZipPackageSource`/`PackageReader` when opening, so `PackageValidator` never sees an unreadable package | `package_unreadable` |
| R-PKG-0a | For an unencrypted stored entry (method 0), the two central-directory sizes must agree even when a runtime limits the read stream to the declared length. Deflated entries can legitimately grow. | `package_unreadable` |
| R-PKG-1 | `manifest.airoom.json` must exist; it must be valid JSON and parse into `PackageManifest`; its size must not exceed `MaxJsonBytes` | `manifest_missing` / `manifest_invalid` / `too_large` |
| R-PKG-2 | Paths must be safe: no `..` segments, no leading `/`, no `\`, no drive letters, no empty segments (`a//b`), no control characters, not too long. **Includes directory entries** | `unsafe_path` |
| R-PKG-3 | Symbolic links are not allowed | `symlink` |
| R-PKG-4 | Paths must not repeat (no duplicates under either ordinal or case-insensitive comparison) | `duplicate_path` |
| R-PKG-5 | File type rules in §5 | `forbidden_type` / `nested_archive` / `unknown_type` |
| R-PKG-6 | Size and count limits above; any excess | `too_large` / `too_many_files` |
| R-PKG-7 | Any file's compression ratio exceeds the limit | `zip_bomb` |
| R-PKG-8 | `files` must correspond one-to-one with actual files: missing, extra, hash mismatch, or size mismatch | `file_missing` / `file_not_listed` / `hash_mismatch` / `size_mismatch` |
| R-PKG-9 | `schema` is supported; `requires.schemas` are supported | `unsupported_schema` |
| R-PKG-10 | `id`, `version`, `kind`, `title`, `license`, `rating` conform to §4 | `id_invalid` / `version_invalid` / `kind_invalid` / `title_invalid` / `license_missing` / `rating_not_allowed` |
| R-PKG-11 | The file that `entry` points to must exist; the room entry must parse and pass `RoomValidator` (one `room_invalid` per issue, with the issue text in `Message`) | `entry_missing` / `room_invalid` |
| R-PKG-12 | When `options.ForDistribution` is true: any item in `models` whose `allow_redistribution` is not true → `redistribution_forbidden`; every item in `models` must correspond to a `.vrm` in the package | `redistribution_forbidden` / `model_not_listed` |
| R-PKG-13 | A project's `.airoom-editor/` must not appear in the package | `editor_data_in_package` |
| R-PKG-14 | Audio files: single file ≤ 20 MiB, total audio per package ≤ 256 MiB | `too_large` |
| R-PKG-15 (v0.2 target) | A `room` / `bundle` package whose `requires.schemas` declares `airoom.scene/0.1` or `airoom.room/0.2` must contain `scene.airoom.json`; whenever this file exists it must parse and pass `SceneValidator`, and model assets it references must actually exist in the package. v0.1 packages do not require this file | `scene_missing` / `scene_invalid` / `asset_missing` |

Validation order does not affect the result set; but **all issues are returned at once**, so creators can fix everything in one pass. After a path issue (R-PKG-2, 3, 4) is found, subsequent content reads for that path must be skipped.

Build and load time also produce the following issue codes (also part of `PackageIssueCodes`):

| Issue code | Scenario |
| --- | --- |
| `credits_missing` | During a distribution build, a model whose `credit_notation` is required does not appear in `CREDITS.md` (§7) |
| `clip_manifest_invalid` | The package root's `clips.airoom.json` is missing, has a mismatched schema, or cannot be parsed; the player logs a warning and continues loading (ADR-0024) |

`settings.airoom.json` (target): when the file exists it must parse as `airoom.settings/0.1` and pass the structure, type, default value, range, dependency, and binding validation in `spec/settings.md`. Structural errors are equivalent to `settings_invalid` and block installation and export; unknown bindings only produce warnings and do not block playback. This rule is added along with the implementation; existing `P-*` tests do not cover it.

## 7. Model licensing (VRM)

When importing a VRM, edit mode reads its license metadata (parsing only the glTF JSON header, without loading meshes) and writes it to `manifest.models[]`:

```json
{ "path": "assets/avatar.vrm", "name": "…", "authors": ["…"], "license": "…",
  "avatar_permission": "everyone", "commercial_usage": "personalNonProfit",
  "allow_redistribution": true, "allow_excessively_violent_usage": false,
  "allow_excessively_sexual_usage": false, "credit_notation": "required" }
```

- Fields are taken from VRM 1.0 meta (`avatarPermission`, `commercialUsage`, `allowRedistribution`, `allowExcessivelyViolentUsage`, `allowExcessivelySexualUsage`, `creditNotation`, etc.); the corresponding VRM 0.x fields are mapped to the same field names.
- The reader implementation (`VrmLicenseReader`) parses only the GLB JSON chunk and does not load meshes or textures; 1.0 (`VRMC_vrm.meta`) takes precedence over 0.x (`VRM.meta`). 0.x mapping: `title`→`name`, `author`→`authors`, `licenseName`→`license`, `allowedUserName` lowercased as `avatar_permission`, `commercialUssageName`'s `Allow`/`Disallow`→`personalProfit`/`personalNonProfit`, `violentUssageName`/`sexualUssageName`'s `Allow`/`Disallow`→true/false. 0.x has no redistribution or credit notation switches; `allow_redistribution` and `credit_notation` remain missing.
- A VRM whose `allow_redistribution` is missing or fails to parse is still registered in `models[]` (path and file name), so a distribution build rejects it instead of letting it through as an undeclared model.
- **When exporting a distributable package** (`ForDistribution`): models whose `allow_redistribution` is not true cannot be exported (R-PKG-12); when `credit_notation` is required, `CREDITS.md` must exist and contain the model's `name` or author, otherwise the export fails (reason code `credits_missing`).
- `avatar_permission` is advisory only: at import and export, edit mode shows creators that "whether AI-driven behavior counts as bestowing personhood" is undecided (see ADR-0005 and section 11 of the design document).

## 8. Round-trip guarantees (R-RT)

- **R-RT-1** Project → exported package → open: the resulting `RoomDefinition` is field-for-field identical to the one in the project (compared with `RoomCanonicalizer.Normalize`).
- **R-RT-2** Exporting the same project content twice produces byte-identical output (§3).
- **R-RT-3** Package → import as project → export again: the resulting `manifest.files` hashes are identical to the original package (apart from `created` and `generator`).

## 9. Library

- Directory layout: `{library}/{id}/{version}/` (package folders) and `{library}/index.json` (installed list: id, version, title, installed_at, source).
- **Install** = validate (must pass R-PKG-1~11 even when `ForDistribution` is false) → extract to a temporary directory (every entry goes through the path safety check, and the target must lie inside the temporary directory) → atomically rename into place → update `index.json`. A failure must not leave half-finished artifacts.
- **Uninstall** = delete the corresponding directory and update the index.
- The library never executes anything from packages.
- Different versions of the same id may coexist; the player opens the highest version by default.
- Home/library uses the package's `preview.png` as the cover; when it is missing, a placeholder image is generated. User overrides of room settings are not written to the library index or package directory; they are stored separately in application settings (`settings.md` §3.1).
- Early versions do not implement Steam Workshop, favorites, or online discovery; the library manages only locally imported packages.
