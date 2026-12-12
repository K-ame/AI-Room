# Host Local API Specification (v0.2, normative document)

The Host (`airoom-host`) is a long-running process: it holds one `World`, provides a local HTTP API, and is responsible for persistence, the event outlet, and the terminal viewer.
The Host's logic lives in the testable class `AirRoomHost`; `Program.Main` only parses arguments and calls it. Tests start `AirRoomHost` directly in-process.

## 1. Startup options

| Option | Description |
| --- | --- |
| `--help`, `-h` | Print usage and exit with code 0 without starting the world |
| `--room <path>` | Required. Room description file. After loading, it is first validated with `RoomValidator`: `AirRoomHost.Start()` throws `ArgumentException` (the message lists all issues), and `Program` prints accordingly and exits with code 2 |
| `--port <n>` | Default 8765. `0` means a random free port; after startup, print one line `listening on http://127.0.0.1:{port}` to standard output (for tests) |
| `--studio-scene <path>` | Opt into the isolated [headless studio](studio.md), using the paired scene JSON. Off by default. |
| `--data-dir <path>` | User data directory (§1.1). Defaults to a platform-specific choice; when given explicitly, it takes precedence |
| `--portable` | Portable mode: the data directory is `airoom-data/` under the program's directory |
| `--token-file <path>` | Default `<data>/token`. If it does not exist, generate 32 random bytes (64 hex digits) and write them with permissions readable only by the current user (0600 on Unix-like systems) |
| `--state <path>` | Default `<data>/state/airoom-state.json` |
| `--no-persist` | Disable world snapshot persistence |
| `--log-level <level>` | `info` (default) or `debug`; controls the rolling logs under `logs/` (operations §2) |
| `--diagnose [<path>]` | Generate a redacted diagnostics zip (written to the data directory by default), then exit with code 0 without starting the world (operations §3) |
| `--config <path>` | JSON overrides for `WorldConfig`; missing items use defaults. `locale` determines the language of automatic logs and plan rejection details (`zh`/`en`/`ja`, default `zh`) |
| `--speed <x>` | Clock speed multiplier, default 1. Used only for demos and tests; uses `ScaledClock` |
| `--bystander` | Pure bystander mode |
| `--view` | Terminal viewer (§8) |
| `--mock-agent` | Built-in demo random Agent (§9). **Not a product feature** |
| `--mock-seed <n>` | Random seed for the demo Agent, used only together with `--mock-agent`, for reproducibility |
| `--webhook <url>` | Event outlet: POST events to this URL (§6) |
| `--webhook-cmd <cmd>` | Event outlet: run this command, with event JSON given on standard input |
| `--wake-cmd <cmd>` | Agent wake: run this command, with the wake payload given on standard input (`agent-wake.md`) |
| `--wake-interval-min <n>` | Heartbeat interval, default 12, minimum 1 |
| `--wake-timeout-s <n>` | Single wake timeout, default 60, minimum 5 |
| `--wake-max-per-hour <n>` | Maximum wakes per hour, default 60; 0 means unlimited |
| `--wake-min-gap-s <n>` | Minimum gap between two wakes, default 10 seconds |

`AirRoomHost` is constructed from `HostOptions`; the fields of `HostOptions` correspond one-to-one with the table above, plus `Clock` (`IClock`; tests inject `ManualClock`) and `Output` (`TextWriter`).

### 1.1 Data directory and exit codes

Default data directory (see `operations.md` §1 for details): Windows `%LOCALAPPDATA%\AIRoom\`; Linux `$XDG_STATE_HOME/airoom` (when unset, `~/.local/state/airoom`); macOS `~/Library/Application Support/AIRoom/`. Inside the directory:

| Path | Content |
| --- | --- |
| `token` | Room token (readable only by the current user) |
| `state/airoom-state.json` | World snapshot |
| `logs/host-YYYYMMDD.log` | Daily rolling logs, single file ≤ 5 MiB, 5 kept |
| `crashes/` | Crash summaries and Windows minidumps (at most 3, each ≤ 200 MiB) |
| `settings.json` | User settings (the diagnostics bundle carries only a redacted copy) |
| `host.lock` | Single-instance lock (PID, process start time, room id) |

Portable mode's data directory is `airoom-data/` under the program directory and can be enabled only explicitly by the user with `--portable` or `--data-dir`; nothing is written to the program directory by default.

On first startup, v0.1's `~/.airoom/token` and the current directory's `airoom-state.json` are read and copied to the new location; the old files are kept, not deleted, and a migration notice is printed once at startup. Clients that read the old token (Agent, MCP) still work.

Exit codes: `0` normal exit or `--diagnose` completed; `1` unhandled exception (one line each to the log and standard error, with no stack trace printed to standard output); `2` argument or room error; `3` a live instance already exists for the same data directory (still alive after waiting 2 seconds, see `operations.md` §7). A stale lock left by a killed process is taken over by the next startup, which points to the log directory.

## 2. Transport and security (R-SEC)

- **R-SEC-1** Listen only on loopback addresses (IPv4 `127.0.0.1`, plus the IPv6 loopback `::1` that `localhost` resolves to). Must not listen on `0.0.0.0`, `::`, or any external address. **No remote access mode is provided** (ADR-0013).
- **R-SEC-2** Except for `GET /health`, all endpoints require `Authorization: Bearer <token>`, compared in constant time; missing or wrong → 401.
- **R-SEC-3** Validate the `Host` header: it must be `127.0.0.1:{port}` or `localhost:{port}`, otherwise reject before authentication (to prevent DNS rebinding). The application layer returns 403 `forbidden_host`; on listener implementations that filter by Host prefix (the managed `HttpListener` on Linux), the request may be rejected by the listener with 404 before reaching the application layer, and both are compliant. In any case, an invalid Host must never reach authenticated business logic.
- **R-SEC-4** A POST's `Content-Type` must be `application/json` (a charset is allowed), otherwise 415; the request body must not exceed 64 KiB, otherwise 413.
- **R-SEC-5** Responses carry no CORS headers.
- **R-SEC-6** The token must not appear in logs, state files, or error messages.
- **R-SEC-7** Never execute any command or code from request content; event outlet commands are given by local configuration, and event content may only be passed via standard input, **never concatenated into the command line**.
- **R-SEC-8** Expose only the endpoints in this table.

## 3. Endpoints

| Method and path | Description | Request body | Success response |
| --- | --- | --- | --- |
| `GET /health` | Liveness check, **no token required** | — | 200 `{"ok":true,"version":"0.1.0"}` |
| `POST /studio/v1/observe` | Studio only. Only health, shutdown and these two studio routes exist in this mode | `{}` | 200 `StudioObservation` |
| `POST /studio/v1/decide` | Studio only. Authenticated, serialized single choice | `StudioRequest` | 200 `StudioReceipt` |
| `POST /observe` | Equivalent to the `room_observe` tool | `{}` (may be empty) | 200 `ObserveResult` |
| `POST /plan` | Equivalent to the `room_plan` tool | `PlanRequest` | 200 `PlanResult` (a rejected plan is also 200, `accepted=false`) |
| `POST /log` | Equivalent to the `room_log` tool | `{"text":"..."}` | 200 `{"ok":true}` |
| `POST /observer` | Set observer presence. The semantics are only "whether someone is currently watching the screen", with no identity, camera, or gaze tracking; used by the viewer window, tests, and the Unity side | `{"present":true}` | 200 `{"ok":true}` |
| `GET /events` | Drain and clear events (for integrations and tests that do not use webhooks) | — | 200 `{"events":[...]}` |
| `GET /state` | For debugging: current snapshot | — | 200 `WorldSnapshot` |
| `POST /shutdown` | Ask the host to stop gracefully. The desktop shell uses it at playback end so state is saved and the data-directory lock is released (same path as Ctrl+C; a `{"ok":true}` response is sent first) | `{}` (may be empty) | 200 `{"ok":true}` |

`PlanRequest` fields: `steps`, `replace`, and two optional hardening fields:

- `plan_id` (1–64 characters, no control characters): a client-generated submission id. Once a submission is accepted, a repeated id returns the first result and is not enqueued again; a duplicate id takes precedence over `if_revision`. Rejected ids are not cached and can be retried.
- `if_revision` (integer): taken from `ObserveResult.revision`. When it differs from the current revision, the entire plan is rejected with `stale_observe` (HTTP is still 200, `accepted=false`).

Both are echoed in `PlanResult` (`plan_id`, `revision`). `ObserveResult.revision` is the monotonically increasing room revision.

Unknown path: 404; a known path with an unsupported method: 405 (the `allow` header lists the available methods).

## 4. Error body

```json
{"error":{"code":"unauthorized","message":"..."}}
```

| code | Status code |
| --- | --- |
| `bad_request` (JSON cannot be parsed, missing fields) | 400 |
| `unauthorized` | 401 |
| `forbidden_host` | 403 |
| `not_found` | 404 |
| `method_not_allowed` | 405 |
| `payload_too_large` | 413 |
| `unsupported_media_type` | 415 |
| `internal` | 500 (the message must not leak stack traces, paths, or tokens) |

## 5. Persistence

- Snapshot write times: every 30 seconds; on normal exit (Ctrl+C / SIGTERM / `POST /shutdown`); after every accepted `plan`.
- Atomic write: write a temporary file first, then replace; never leave half a file.
- At startup, if the state file exists and its `RoomId` matches the room, import it; otherwise rename the old file to `.bak` and start with fresh state (printing a warning). A corrupt file is likewise renamed to `.bak`; must not crash.
- After import, call `World.AbandonPlan()` once: character state, object state, and the life log are preserved, but plans submitted before shutdown are not replayed, and world time is aligned directly with the local clock (`world-core.md` R-TIME-4).
- The state file carries a `schema` (currently `airoom.state/1`). An unrecognized schema is handled like any other unimportable file: rename to `.bak`, print a warning containing the schema value, and start with fresh state. Old files without a `schema` are read using the current format.
- The snapshot contains the life log and no token.

## 6. Event outlet

- **Event outlet configured** (`--webhook` or `--webhook-cmd`): each tick calls `World.DrainEvents()` (throttling already included) and delivers the events; in this case `GET /events` always returns an empty list.
- **No event outlet configured**: the tick does not take events; events stay in the World for `GET /events` to take.
- With `--webhook`: `POST` JSON (`application/json`) for each event, 5-second timeout, up to 2 retries on failure, then discard; **must not block the tick thread**.
- With `--webhook-cmd`: start the command once per event, with the event JSON written to its standard input; terminate it on a 5-second timeout; likewise must not block.
- The event JSON is a `WorldEvent` (`event`, `at`, `digest`).
- With `--wake-cmd`, the tick also feeds the same filtered batch of events to the wake buffer; when configured together with `--webhook*`, the two consumers each receive the events without blocking each other. In this case `GET /events` likewise always returns an empty list.
- The Agent wake scheduler reuses the same process-startup and standard-input mechanism (`CommandProcess`); rules are in `docs/spec/agent-wake.md`; the wake payload contains only `wake`/`at`/`events`/`truncated`, with no token.

## 7. Clock and tick

Every 500 ms, the background calls `World.Tick()` once. By default it uses `SystemClock`; `--speed` uses `ScaledClock`; tests inject `ManualClock` and call `AirRoomHost.TickOnce()` manually.

## 8. Terminal viewer (`--view`)

When output is redirected (not a terminal), it is appended line by line, printing one line each time an activity starts or ends; when it is a terminal, the screen is redrawn every 2 seconds: simulated time, position and posture, current activity and remaining time, queue, observer presence, and recent logs. Display only; must not affect world state.

## 9. Built-in demo Agent (`--mock-agent`)

For demos and stress testing only. Behavior: wake once every `wake_min` **simulated** minutes (default 10); if the AI is idle, randomly pick 1–3 available steps from the room and submit them (use some object for 10–40 minutes, or rest on the sofa, occasionally adding an emote); when the observer is present and the camera can be approached, submit `approach_camera` with a small probability (default 2%). It must go through the same public interface as a real Agent (`World.Observe/Plan`), and **must not** modify internal state directly. The random seed can be specified with `--mock-seed`, guaranteeing reproducibility.
