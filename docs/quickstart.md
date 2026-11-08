# Quickstart: Run a Room That Lives on Its Own in 10 Minutes

All you need is the .NET 10 SDK; Unity is not needed yet. Run the commands below from the repository root.

## 1. Build and Self-Check

```bash
dotnet build AIRoom.sln -c Release
dotnet run --project tests/AIRoom.Tests -c Release -- --strict
```

The last line should read `N passed, 0 failed, 0 todo`. If it fails, fix the build/tests first and do not continue.

## 2. Start the Host (with a Demo Agent)

```bash
dotnet run --project src/AIRoom.Host -c Release -- \
  --room samples/rooms/studio_01.room.airoom.json \
  --mock-agent --speed 60 --view
```

- `--speed 60`: 1 real minute = 1 simulated hour, so you can see day/night changes right away. Remove it for real-time speed.
- `--view`: shows the character's current activity in the terminal; when output is redirected it appends line by line, and when it is a terminal it refreshes every 2 seconds.
- `--mock-agent`: a random Agent for demos/stress testing only, not a product feature.
- On first start it generates a token in the data directory and writes a world snapshot. Default data directories: Windows `%LOCALAPPDATA%\AIRoom\`, Linux `$XDG_STATE_HOME/airoom` (default `~/.local/state/airoom`), macOS `~/Library/Application Support/AIRoom/`. The directory contains `token`, `state/airoom-state.json` and `logs/` (see [`spec/host-api.md`](spec/host-api.md) §1.1).
- The v0.1 `~/.airoom/token` and the `airoom-state.json` in the current directory are copied to the new location on first start, with the original files kept, and a notice is printed once at startup.
- Seeing `listening on http://127.0.0.1:8765` means startup succeeded. Keep this terminal open.

## 3. Watch It and Give It a Life over HTTP

Open another terminal. First read the token.

PowerShell:

```powershell
$token = (Get-Content "$env:LOCALAPPDATA\AIRoom\token" -Raw).Trim()
$headers = @{ Authorization = "Bearer $token" }

# See what is happening now
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:8765/observe `
  -Headers $headers -ContentType application/json -Body '{}'

# Submit a plan: sit at the desk for 20 minutes
$plan = '{"steps":[{"type":"idle","posture":"sit","at":"desk_chair","duration_min":20}]}'
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:8765/plan `
  -Headers $headers -ContentType application/json -Body $plan
```

bash / curl:

```bash
# Linux/macOS data directory; on Windows Git Bash use "$LOCALAPPDATA/AIRoom/token"
TOKEN=$(cat "${XDG_STATE_HOME:-$HOME/.local/state}/airoom/token" 2>/dev/null || cat "$HOME/Library/Application Support/AIRoom/token")
curl -s -X POST http://127.0.0.1:8765/observe \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" -d '{}'
curl -s -X POST http://127.0.0.1:8765/plan \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"steps":[{"type":"idle","posture":"sit","at":"desk_chair","duration_min":20}]}'
```

When a plan is rejected, HTTP is still 200 and the response contains `"accepted": false` and the reasons in `rejected[]`; fix the causes and retry. See [`spec/host-api.md`](spec/host-api.md) for the complete endpoints and error bodies.

## 4. Connect Your Own Agent (MCP)

`airoom-mcp` is a very thin stdio adapter that forwards the three tools to an already running Host. Build it first:

```bash
dotnet build src/AIRoom.Mcp -c Release
```

In a client that supports **MCP 2026-07-28**, configure it as follows (replace the paths for your machine):

```json
{
  "mcpServers": {
    "airoom": {
      "command": "dotnet",
      "args": ["<repo path>/src/AIRoom.Mcp/bin/Release/net10.0/airoom-mcp.dll"],
      "env": {
        "AIROOM_URL": "http://127.0.0.1:8765",
        "AIROOM_TOKEN_FILE": "<data directory>/token"
      }
    }
  }
}
```

Then give the Agent a life-guide prompt, for example [`samples/prompts/life_guide.zh.md`](../samples/prompts/life_guide.zh.md) or the English version. There are only three tool definitions: `room_observe`, `room_plan`, `room_log`; every client request must carry `_meta`. Legacy clients receive `-32601`; this is specified behavior, not a failure. See [`spec/mcp-shim.md`](spec/mcp-shim.md) for protocol details.

Without a modern client, you can verify manually through standard input:

```bash
dotnet src/AIRoom.Mcp/bin/Release/net10.0/airoom-mcp.dll
```

Then type it in line by line (or let a JSON-RPC-capable tool generate it):

```json
{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}
```

## 5. Scheduled Wakes (Reference Client)

Early versions have no built-in wake scheduler. The recommended option is the reference client `airoom-agent` in the repository: it completes the `observe → plan → log` loop, automatically manages `plan_id` and `if_revision`, retries `stale_observe`, and sleeps according to `next_wake_hint_min` (not a fixed grid). See [`spec/agent-client.md`](spec/agent-client.md) for the client contract.

Build:

```bash
dotnet build src/AIRoom.Agent -c Release
```

Run it (DeepSeek by default; any OpenAI Chat Completions-compatible endpoint works):

```bash
export DEEPSEEK_API_KEY=...        # PowerShell: $env:DEEPSEEK_API_KEY = "..."
dotnet run --project src/AIRoom.Agent -c Release -- \
  --duration-min 120 --out ./airroom-agent-run
```

`--once` runs only once; `--help` shows all parameters. Start the Host as described in section 1 first; the client reads the `token` in the data directory (Windows `%LOCALAPPDATA%\AIRoom\token`), and the old `~/.airoom/agent-token` and `~/.airoom/token` still work as fallbacks. Each wake writes to `wakes.jsonl`; raw responses are in `raw/`.

The Host can also wake the Agent proactively (v0.2). Add `--wake-cmd` to the Host; the command runs a single decision round and exits, and the wake payload (JSON) is provided on standard input:

```bash
dotnet run --project src/AIRoom.Host -c Release -- \
  --room samples/rooms/studio_01.room.airoom.json \
  --wake-cmd 'your-agent-cli --one-turn'
```

Events, observer changes and heartbeats are merged into a single wake; the default heartbeat is 12 minutes, the per-wake timeout is 60 seconds, at most 60 wakes per hour, with at least 10 seconds between two wakes; adjust these with `--wake-interval-min`, `--wake-timeout-s`, `--wake-max-per-hour` and `--wake-min-gap-s`. After receiving the payload, the Agent should still `POST /observe` before deciding whether to `POST /plan`; the payload is not authoritative state. See [`spec/agent-wake.md`](spec/agent-wake.md) for the full rules.

If you want to keep only minimal polling, there are two example scripts in the repository. They **do not** do merging, rate limiting, backoff, hint sleeping, idempotency or stale handling, and are only suitable for verifying the pipeline.

bash:

```bash
AGENT_CMD='your-agent-cli --one-turn' \
INTERVAL_MIN=12 \
PROMPT_FILE=samples/prompts/life_guide.en.md \
bash samples/scripts/wake-loop.example.sh
```

PowerShell:

```powershell
$env:AGENT_CMD = 'your-agent-cli --one-turn'
.\samples\scripts\wake-loop.example.ps1 `
  -IntervalMin 12 -PromptFile samples\prompts\life_guide.en.md
```

`AGENT_CMD` must be your own Agent command that can complete one round non-interactively and read standard input. Room content is never spliced into this command line.

## 6. Stopping and Restarting

Press `Ctrl+C` in the Host terminal. A normal exit saves state; starting next time with the same `--room` continues from there. To see a brand-new day, use a different `--state` path or add `--no-persist`.

Common switches:

| Switch | Purpose |
| --- | --- |
| `--port 0` | Random port; the startup line prints the actual port |
| `--bystander` | Pure bystander mode: the Agent cannot see observers or cameras |
| `--speed <x>` | Simulated-time multiplier |
| `--no-persist` | Do not write the state file |
| `--data-dir <path>` | Specify the data directory (platform default) |
| `--portable` | Write data to `airoom-data/` under the program directory |
| `--token-file <path>` | Specify the token file |
| `--log-level debug` | Log every request and more diagnostics |
| `--diagnose [<zip>]` | Generate a redacted diagnostics bundle and exit without starting |

## 7. Full Command-Line Pipeline (Agent / Automated Acceptance)

Besides editing projects, `airoom-edit` can also complete **export → install → play** without opening the UI. The player needs a Unity build (`AIRoomPlayer.exe`) to exist first; the CLI looks for it first in its own directory, then in the repository build output, and it can also be specified with `--player`.

```bash
dotnet build src/AIRoom.Edit -c Release

# 1. Export a deterministic package (when --out is a directory, it is written as <id>-<version>.airoom)
dotnet run --project src/AIRoom.Edit -c Release -- export \
  --project <project directory> --out ./out/room.airoom

# 2. Install into the local library (default %LOCALAPPDATA%\AIRoom\library)
dotnet run --project src/AIRoom.Edit -c Release -- install ./out/room.airoom

# 3. Play, then stop automatically after 10 seconds; the returned JSON has ready=true and stopped=duration
dotnet run --project src/AIRoom.Edit -c Release -- play <id> --seconds 10
```

- Every command writes exactly one JSON object to standard output; exit code `0` is success, `1` rejected, `2` usage error.
- `export` first checks author settings, the room, the scene and performance clips, and leaves no package file on failure; it does not take the session lock, so it can export while the editor is open.
- `play` only passes the token file path to the Host/Player and does not read its contents; `--seconds` ends playback when the time is up, and `--surface window|pet|wallpaper` selects the surface.
- The sample project `samples/projects/studio_01` has performances that reference clip ids that exist only in the author's editor; exporting it directly yields `clip_preflight_failed`. Fill in or remove these performances in the editor first, or use a project without `performances`.

## 8. Troubleshooting

- **401**: wrong token. Make sure you are reading the `token` in the data directory (Windows `%LOCALAPPDATA%\AIRoom\token`) and that the Host uses the same `--token-file`, and that the request header is `Authorization: Bearer <token>`.
- **Exit code 3**: a Host is already running on the same data directory. Close the old instance, or give the new instance a different `--data-dir`. A lock left behind by an abnormal exit is taken over automatically, and the log directory is printed.
- **Want to see logs or report a problem**: logs are in the `logs/` of the data directory; `--diagnose` generates a local zip that contains no token or home-directory paths, which you can send manually; the Host never uploads it.
- **Port in use**: switch to `--port 8766` and change `AIROOM_URL` at the same time.
- **Room fails to start**: the Host exits with code 2, and standard error lists all validation problems; confirm the environment with the sample room first.
- **MCP does not respond**: first confirm the Host is running; MCP does not start the Host itself. Only JSON-RPC lines appear on stdout; logs go to stderr.
- **Agent does not call tools**: confirm the client supports 2026-07-28, and give it the life-guide prompt as a system prompt or as the initial conversation content.

