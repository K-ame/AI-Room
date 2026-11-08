# Architecture Overview (v0.1)

This document covers only **structure and boundaries**. Behavior details are in `docs/spec/`.

`ADR-00xx` citations refer to internal architecture decision records, which are not published with this repository.

## 1. In a Nutshell

AI Room is an **editor and player** in the vein of Wallpaper Engine / RPG Maker: it can **open, download, import and play** rooms, and also **edit, save and export** rooms.
A room lets the user's own Agent move in. **The truth of the world is an engine-independent logical state**; rendering, body and gaze are merely the "performance" of that state, running only while someone is watching.

## 2. Product Shape: Player and Edit Mode as One (ADR-0008)

```
         Creator                                               User
   ┌──────────────────────┐                      ┌──────────────────────┐
   │ Edit mode            │ Export               │ Player               │
   │ Create · Edit · Save │ ──────▶ .airoom ───▶ │ Open · Run           │
   │ Import assets        │ package (immutable)  │ Library · Download   │
   └──────────┬───────────┘                      └───────────┬──────────┘
              │ read/write                                   │ install/open
  Project (folder, editable)                   Library (installed packages)
```

- **Project**: an editable folder on disk (mostly text, suitable for Git). **Package**: the `.airoom` zip exported from a project — immutable, verifiable, distributable. **Library**: the directory of installed packages.
- **Starts on Home / Library by default**, not straight into the 3D editor; see `docs/spec/editor-ui.md` for the full Home playback, editing and settings shell (ADR-0019).
- Playback has three surfaces: normal window/fullscreen, desktop pet mini-window, desktop wallpaper; all three share the same runtime, scene and world state — they are not three players (ADR-0021, `docs/spec/presentation-modes.md`).
- Edit mode is a **runtime feature** of the application, not a Unity Editor script; creators do not need to install Unity.
- **Round-trip guarantee**: a package exported by edit mode must, when opened by the player, yield a logical room identical to the one at edit time (there is a test).
- A Workshop (later) item is just a package; subscribed items enter the library. The format does not need to change for Steam.

## 3. Layers and Dependency Direction

```
   Agent (the user's own, out of process)
        │  MCP (stdio) or HTTP
   airoom-mcp  (src/AIRoom.Mcp)  thin adapter
        │  local HTTP (127.0.0.1 + token)
   airoom-host  (src/AIRoom.Host)  long-running process: API · persistence · event outlet · viewer
        │  direct reference
   AIRoom.Core  (src/AIRoom.Core)  World Core: world state · plan queue · scheduling · log · events
        ▲                         ▲                         ▲
        │                         │                         │
   AIRoom.Editing            AIRoom.Packaging          IWorldListener (the only seam)
   edit model: document ·    package & project:        │
   commands · undo ·         format · validation ·     ▼
   migration · inference     build · read · library    Engine adapter (Unity)
                                                       body layer · camera · runtime UI
```

**Dependencies may only point downward or to Core.** Core knows no other project; Editing, Packaging and Presentation depend only on Core; Settings depends only on the BCL. Host depends on Core and Packaging; Shell depends on Core, Editing, Packaging and Settings; `AIRoom.Edit` depends on Core, Editing, Packaging and Settings, and only handles CLI IO, argument parsing and starting the playback process; the Unity layer depends on all of them, subscribing to Core through `IWorldListener` and reporting observer presence through the Host's `POST /observer`.

## 4. Projects and Responsibilities

| Project | Target framework | Responsibilities | Prohibited |
| --- | --- | --- | --- |
| `AIRoom.Core` | netstandard2.1, C# 9 | Room model, validation, plans and scheduling, logs, events, snapshots, listener seam | Reference UnityEngine / System.Text.Json / any NuGet; read the system clock (except `Clock.cs`); random numbers; IO |
| `AIRoom.Editing` | netstandard2.1, C# 9 | Room document, edit commands, undo/redo, canonicalization, migration, inference interfaces and default-rule inference | Reference UnityEngine/UnityEditor; IO; any NuGet |
| `AIRoom.Packaging` | netstandard2.1, C# 9 | Project and package formats, `PackageValidator`, building and reading packages, library management; JSON through `IJsonCodec` | Reference UnityEngine; any NuGet; use untrusted paths directly against the file system |
| `AIRoom.Presentation` | netstandard2.1, C# 9 | Engine-independent performance selection, cue matching and camera direction (`PerformanceSelector`, `CueMatcher`, `CameraDirector`) | Reference UnityEngine; change Core state; camera movement; random numbers; IO and networking |
| `AIRoom.Settings` | net10.0 | Four-layer settings model and persistence, project overrides, author declaration validation, binding whitelist and resolution (`AppSettingsStore`, `ProjectSettingsStore`, `AuthorSettingsValidator`, `AuthorSettingsResolver`) | Reference WPF/Unity; execute author declarations; networking or telemetry; change Core/Host contracts |
| `AIRoom.Edit` | net10.0 | Authoring-plan CLI (`airoom-edit`): reads plans and projects, invokes edit commands through `AuthoringExecutor`, atomically writes to disk after validation; `export` builds a package, `install` installs it into the library, `play` starts the local Host + Player; `apply` holds the session lock | Modify DTOs or JSON fields directly; networking; read Host token contents; call models; any NuGet |
| `AIRoom.Host` | net10.0 | HTTP API, tokens and security, persistence, event outlet, viewer, demo Agent, `AirJson`, `SystemTextJsonCodec` | Reference NuGet packages (BCL only); change Core behavior |
| `AIRoom.Mcp` | net10.0 | stdio MCP server forwarding the three tools | Hold state; write to standard output (except JSON-RPC) |
| `AIRoom.Tests` | net10.0 | Executable specification (contract tests) | Depend on a NuGet test framework (zero dependencies; any agent and CI can run it directly) |

In addition there is the Unity layer: `AIRoom.Unity.Runtime` (player), `AIRoom.Unity.EditorMode` (edit-mode runtime UI), `AIRoom.Unity.Library` (library management UI and downloads, later).

## 5. Core Mechanisms

**Plan → Segment.** The Agent submits 1–5 steps with durations; the World expands the steps into segments (move, use, stay...), executed in time order. The Agent does not take part in execution, so wakes can be sparse and cheap.

**Logic first, perform on watch (ADR-0004).** When nobody is watching, only Core and the interface layer run, and the AI's life continues as logical state. When someone is watching, the engine side subscribes to `IWorldListener` and restores the current segment and pose as visuals. Core therefore knows nothing of "the visuals".

**Inform, do not command.** Events (an observer arrived, an activity ended, the daypart changed) are only information; whether the AI reacts is decided by the Agent. The Core only sets "sparsity" guardrails (a cooldown for approaching the camera).

**Packages are untrusted input (ADR-0005, 0008).** Every path, size, type and content that comes from a package must pass through `PackageValidator` before use. A package contains only data, no code.

## 6. Public Contracts (changes require an ADR)

1. DTOs in `Models.cs`: field names and meanings (and the JSON shapes they correspond to).
2. `schemas/tools.json`: the names, parameters and descriptions of the three tools.
3. `schemas/room.schema.json`: the room description file format (including revision `airoom.room/0.2`); see `docs/spec/scene-composition.md` for `airoom.scene/0.1`.
4. `docs/spec/package-format.md`: package and project formats, manifest fields, validation rules, reason codes.
5. `docs/spec/host-api.md`: endpoints, status codes, error bodies, security rules.
6. `docs/spec/audio.md`: audio declarations and playback boundaries (v0.2 target).
7. `docs/spec/agent-wake.md`: the Agent wake contract (v0.2 target); for the v0.1 client's own wake loop, `plan_id`, revision and hint sleeping, see `docs/spec/agent-client.md`.
8. `docs/spec/operations.md`, `docs/spec/performance.md`: data and diagnostics, distribution, resource budgets.
9. `docs/spec/mcp-shim.md`: the protocol revision used by the MCP adapter (2026-07-28), request metadata, methods, error codes and result shapes.
10. `IWorldListener`, `IEditCommand`, `IPackageSource`, `IJsonCodec`, `IInferenceProvider`: the seams between layers.
11. `docs/spec/editor-ui.md`, `docs/spec/settings.md` and `schemas/settings.schema.json`: the modes and layout of Home/Editor/Runtime, four-layer settings, the author declaration file `settings.airoom.json` and the binding whitelist.
12. `docs/spec/authoring.md`: agent authoring during editing and the full-pipeline interface — plan format, operation vocabulary, `export` / `install` / `play`, error codes, writing to disk and the concurrency lock (ADR-0025).

## 7. Cross-Cutting Concerns

- **Load budget.** The idle cost while nobody is watching must be low: the Host tick only does O(queue length) work and does not allocate large objects; snapshot writes to disk occur at most once every 30 seconds.
- **Determinism and testability.** Time only goes through `IClock`; Core has no randomness; package export is reproducible (identical content is byte-for-byte identical).
- **Data is content.** Rooms, character capability declarations and everything in a package are pure data, so they can be distributed safely.
- **Platform isolation.** Platform code such as Steam lives in a separate assembly, is invoked through interfaces and does not enter the core path (ADR-0007).
- **Local-first.** Zero telemetry, no account, no networking by default; data, logs and crash dumps all stay on the local machine (ADR-0013).
- **One room, many views.** The room is instantiated and simulated only once; multiple cameras share the same scene, animation and object state, synchronized in real time. Duplicating the scene per camera or running a separate set of state per camera is forbidden. Culling and LOD use Unity's built-in mechanisms; outside the camera view only body presentation and rendering stop, while logic and behavior continue (ADR-0009, ADR-0014, R-PERF-6~8).

## 8. Directory Structure

```
AIRoom/
  docs/                     architecture · spec/
  schemas/                  tools.json · room.schema.json · settings.schema.json (contracts)
  samples/                  sample rooms · scene-composition project (projects/studio_01) · prompts · wake scripts
  src/AIRoom.Core/          World Core
  src/AIRoom.Editing/       edit model
  src/AIRoom.Packaging/     packages and projects
  src/AIRoom.Presentation/  performance selection and camera director (pure logic, no engine)
  src/AIRoom.Settings/      four-layer settings, project overrides, author declaration validation (pure logic, no UI)
  src/AIRoom.Edit/          authoring-plan CLI (airoom-edit)
  src/AIRoom.Host/          long-running process
  src/AIRoom.Mcp/           MCP adapter
  tests/AIRoom.Tests/       contract tests (executable specifications)
```

## 9. Scope and Non-Goals

The following are **explicitly not done**, with no hidden switches reserved:

- Remote viewing, multi-device sync, mobile. The Host only listens on loopback.
- Built-in AI. The Agent is always the user's external process (ADR-0003).
- A vitals layer such as health or satiety, or any built-in needs model. When state is needed, the external Agent maintains it itself; the room does not presuppose "what should be done".
- Built-in audio, voice assets and TTS synthesis. Only playback is provided; assets are imported by the author (ADR-0011).
- Telemetry, accounts, usage statistics, automatic crash report uploads (ADR-0013).
- Code inside packages, plugin execution. Packages are untrusted pure data (ADR-0005).
- Windows services/system daemons, self-update in the Steam environment.
- Duplicating the room, character or animation for each camera, or letting each camera run its own set of world state. Multiple views must share one scene (ADR-0009).
- A custom renderer, culler or animation scheduler; frustum/occlusion culling, LOD and batching use Unity's built-in mechanisms (ADR-0014).
- Early versions do not do online Workshop, favorites, online discovery, ratings/reviews, accounts or cloud sync; the UI does not show empty-shell entry points (ADR-0019).
- Author settings do not execute scripts, plugins or expressions, and cannot bind arbitrary behavior outside the whitelist (ADR-0018).

