# MCP Shim Specification (v0.1, normative specification)

Protocol revision: **MCP 2026-07-28** (stateless, metadata carried with each request). See ADR-0015 for the decision.
`airoom-mcp` is a very thin stdio MCP server that forwards three room tools to the running Host. It holds no state.
The logic lives in the testable class `McpServer`; `Program.Main` only parses arguments and environment variables.

## 1. Transport

- stdio, newline-delimited JSON-RPC 2.0 messages (the stdio transport of the MCP specification). One message per line; a message must not contain newlines.
- **Standard output may contain only JSON-RPC messages**; all logs go to standard error.
- Configuration: `AIROOM_URL` (default `http://127.0.0.1:8765`), `AIROOM_TOKEN`, or `AIROOM_TOKEN_FILE`. When not specified explicitly, read `token` from the data directory (Windows `%LOCALAPPDATA%\AIRoom\token`, Linux `$XDG_STATE_HOME/airoom/token`, macOS `~/Library/Application Support/AIRoom/token`), then fall back to the legacy `~/.airoom/token`. If none can be read, tool calls return `isError`; the shim must not crash.
- **No sessions, no handshake.** It does not implement `initialize` / `notifications/initialized`, nor does it retain protocol version, capabilities, or client identity between requests. Every request must be self-describing.

## 2. Request Metadata

Each request's `params._meta` must contain the following fields (`params` itself may contain only `_meta`):

| Key | Type | Required | Description |
| --- | --- | --- | --- |
| `io.modelcontextprotocol/protocolVersion` | string | yes | This server accepts only `"2026-07-28"` |
| `io.modelcontextprotocol/clientCapabilities` | object | yes | Client capabilities; this server uses none of them, but the field must be present |
| `io.modelcontextprotocol/clientInfo` | object | no | Client name and version, used only for diagnostics |

- Missing required fields or wrong field types → `-32602` (Invalid params).
- A version other than `"2026-07-28"` → `-32022` (UnsupportedProtocolVersion), with `error.data` set to `{"supported":["2026-07-28"],"requested":"<requested version>"}`.
- Every **result**'s `_meta` carries `io.modelcontextprotocol/serverInfo: {"name":"airoom","version":"0.1.0"}`.
- Every result must carry `resultType`; this shim only produces `"complete"` and never `"input_required"`.

## 3. Supported Methods

| Method | Behavior |
| --- | --- |
| `server/discover` | Returns `resultType: "complete"`, `supportedVersions: ["2026-07-28"]`, `capabilities: {"tools":{"listChanged":false}}`, `_meta.serverInfo`, `instructions`, `ttlMs: 3600000`, `cacheScope: "public"` |
| `tools/list` | Returns `resultType: "complete"`, `tools` (field-for-field identical to `schemas/tools.json`, in the same order), `ttlMs: 3600000`, `cacheScope: "public"`; does not return `nextCursor` |
| `tools/call` | See §4; the result carries `resultType: "complete"` and `_meta.serverInfo` |
| Other requests with an `id` | Error `-32601` (Method not found) |
| Other notifications (no `id`) | Ignored; no output is written |

- `initialize`, `notifications/initialized`, and `ping` are not part of 2026-07-28. Any `initialize` or `ping` received is answered as an unknown method with `-32601`; the `initialize` error message and `error.data.supported` must state that `"2026-07-28"` is supported, so legacy clients can produce a diagnosable message. This shim does **not** fall back to the legacy handshake (ADR-0015).
- `subscriptions/listen` is not implemented: the tool set is fixed and `listChanged` is `false`.
- `tools/list` does not implement pagination; if a `cursor` appears in the request, return `-32602`.

Error codes: an unparseable line → `-32700` (`id` is null); a structurally invalid request → `-32600`; missing `tools/call` arguments or an unknown tool name → `-32602`.

## 4. Tool Calls

| Tool | Forwarded to | Parameters |
| --- | --- | --- |
| `room_observe` | `POST /observe` | None |
| `room_plan` | `POST /plan` | Forwarded as-is (`steps`, `replace`, `plan_id`, `if_revision`) |
| `room_log` | `POST /log` | Forwarded as-is (`text`) |

- Success: `result = {"resultType":"complete","content":[{"type":"text","text":"<raw JSON returned by the Host>"}],"isError":false,"_meta":{"io.modelcontextprotocol/serverInfo":{"name":"airoom","version":"0.1.0"}}}`.
- Host returns non-2xx: `isError = true`, and `text` is the raw Host error body.
- Connection failure, timeout (10 seconds), or missing token: `isError = true`, and `text` is a readable message (for example, "the room is not running; start airoom-host first"), without leaking tokens or stack traces.
- Unknown tool name: protocol error `-32602`.
- A plan **rejected** by the room (`accepted=false`) is not an error: `isError = false`; the agent reads `rejected` and corrects itself.

## 5. Client Configuration Example

```json
{
  "mcpServers": {
    "airoom": {
      "command": "dotnet",
      "args": ["run", "--project", "/path/to/AIRoom/src/AIRoom.Mcp", "-c", "Release", "--no-build"],
      "env": { "AIROOM_URL": "http://127.0.0.1:8765" }
    }
  }
}
```

After release, the configuration can point directly at the `airoom-mcp` executable. Clients must send `_meta` per 2026-07-28; legacy clients receive `-32601`.
