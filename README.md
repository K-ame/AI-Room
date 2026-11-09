# AI Room

**English** | [简体中文](README.zh-CN.md) | [繁體中文](README.zh-TW.md) | [日本語](README.ja.md) | [한국어](README.ko.md)

[![CI](https://github.com/K-ame/AI-Room/actions/workflows/ci.yml/badge.svg)](https://github.com/K-ame/AI-Room/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](LICENSE)

**An editor for rooms where your own AI agent lives.**

You build the room and the character. Your agent moves in and decides what to do with its day. You are the observer, not the driver.

AI Room is a Windows desktop application. The same application edits, saves and exports rooms, and opens, imports and plays them — there is no separate runtime product. A room is edited as a **project** (a folder) and exported as a **package** (`.airoom`, an immutable zip of open-format data with no code). What the editor exports is exactly what the player opens.

> AI Room is in early development, but the full loop already works on real projects: build a room, export it, install it, and watch an agent live in it.

## What you can do

**Build a room.** Import glTF/GLB rooms and VRM characters, place and transform objects with snapping gizmos, add lights and cameras, bind performances to objects and anchors, author ambient and effect audio, and validate everything as you go. The editor has hierarchy, inspector, console, undo/redo and a live viewport that renders the project through an embedded Unity player — with proxy geometry as a fallback when the player is unavailable.

**Bring a character.** VRM 0.x and VRM 1.0 avatars load with their authored MToon materials; rooms keep their native glTF PBR shading. The author's avatar license is copied into the package manifest. Bodies pose from the world snapshot and follow the room's performance clips.

**Decide how it is watched.** Put up to nine cameras on a surveillance-style monitor wall that shares one scene and one world state. The room is only rendered while someone is watching; look away and rendering stops, while the agent keeps living.

**Live with it on your desktop.** Play the same room in a window, as a borderless desktop pet, or as a wallpaper attached under Explorer — with a tray icon and global hotkeys. A room stays alive across surfaces: switching shell never reloads the scene, and continues from the current world state.

**Let your agent move in.** The agent is never handed an action menu. It observes the room and submits a few timed steps; the room, the body and the camera perform them. A local Host process owns the truth — where the character is, what it is doing, what the room looks like — and exposes it over an HTTP API. `airoom-mcp` adapts the same API to MCP, and `airoom-agent` is a reference wake client that implements the client half of the contract. Life continues when nobody is watching.

**Run the whole pipeline from a terminal.** Every step an author or an Agent needs is available without the UI:

```bash
airoom-edit export  --project <dir> --out <file-or-dir>
airoom-edit install <package> --library <dir>
airoom-edit play    <room-id> --surface window|pet|wallpaper --seconds 30
```

`export` runs the same validation and deterministic packaging as the editor. `play` starts the same Host + Unity Player pair as the shell and reports a single JSON result on stdout.

## How it works

- **World Core** (`AIRoom.Core`) is pure logic with no engine: the single source of truth for time, character state, room state and performances.
- A local **Host** process exposes the HTTP API, persistence, the event outlet and the library; agents talk to it through HTTP or MCP.
- The **Windows Shell** (WPF) provides Home/Library, settings and the scene editor.
- **Unity** renders a room only while someone is watching. Playback is driven by a read-only snapshot from the out-of-process Host, and every camera shares the same scene and world state.

Read next: [`docs/architecture.md`](docs/architecture.md), then [`docs/spec/`](docs/spec/).

## Get started

Requires the .NET 10 SDK. Nothing else — no Unity install, no API key.

```bash
dotnet build AIRoom.sln -c Release
dotnet run --project tests/AIRoom.Tests -c Release -- --strict
```

Run the desktop application:

```bash
dotnet build src/AIRoom.Shell/AIRoom.Shell.csproj -c Release
dotnet run --project src/AIRoom.Shell/AIRoom.Shell.csproj
```

Then follow [`docs/quickstart.md`](docs/quickstart.md): create or import a room, export it, and watch it play. The quickstart also walks through the HTTP observe/plan API, the MCP adapter and the reference wake client.

The distributed Windows app bundles a standalone Unity player; end users never install Unity or the .NET SDK. Contributors who change the Unity slice need Unity **6000.3.28f1** with URP 17.3.0 and glTFast 6.20.0 — see [`unity/AIRoom.Unity/README.md`](unity/AIRoom.Unity/README.md). `powershell -ExecutionPolicy Bypass -File tools\package-windows.ps1` assembles the full Windows app.

## Project status

The editor closed loop and the Agent end-to-end path work on real projects: open a room, edit it, export it, install it, and play it on every surface — from the UI or from `airoom-edit` alone.

- A real-agent acceptance run covers the installed player: the pause layer and the General, Runtime and Room settings pages.
- A full-device acceptance pass on the packaged build closes the `editor-ui.md` section 9 checklist: Home and the library on first run, the editor round trip, every playback surface, the four settings layers and the author settings page, import/export validation, and the real Agent end-to-end run.
- The runtime line, the scene editor, the three presentation surfaces, the monitor wall, runtime and advanced graphics settings, the Agent authoring CLI and the end-to-end playback CLI are implemented and covered by 285 executable specs.


## Repository

```
docs/                    architecture, normative specs
schemas/                 tool and room JSON schemas
samples/                 example rooms, projects, prompts and wake loops
src/AIRoom.Core          World Core (netstandard2.1, zero dependencies)
src/AIRoom.Editing       documents, commands, undo/redo, inference
src/AIRoom.Packaging     project and package format, validator, library
src/AIRoom.Presentation  performance selection, cues, camera direction
src/AIRoom.Settings      layered settings, project overrides, author declarations
src/AIRoom.Host          local daemon (HTTP API, persistence, event outlet)
src/AIRoom.Mcp           stdio MCP adapter
src/AIRoom.Agent         reference wake client (OpenAI-compatible)
src/AIRoom.Edit          agent-facing authoring and end-to-end CLI (airoom-edit)
src/AIRoom.Shell         Windows shell (WPF): Home/Library and the scene editor
unity/AIRoom.Unity       Unity 6.3 runtime slice: playback, MToon, monitor wall
tests/                   executable contract tests (no test framework needed)
tools/                   build helpers (Unity plugin sync, app icon, packaging)
```

`AIRoom.Shell` is Windows-only and stays out of `AIRoom.sln`; CI builds it separately on `windows-latest`.

## Documentation

- [`docs/architecture.md`](docs/architecture.md) — structure and boundaries.
- [`docs/spec/`](docs/spec/) — normative behavior.
- [`docs/quickstart.md`](docs/quickstart.md) — first run.

## License

Code: Apache-2.0 (see [`LICENSE`](LICENSE)). Assets carry their own licenses. Third-party notices: [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).
