# MCP 适配器规格（v0.1，规范性文档）

协议修订：**MCP 2026-07-28**（无状态、每请求自带元数据）。决策见 ADR-0015。
`airoom-mcp` 是一个很薄的 stdio MCP 服务器，把三个房间工具转发给运行中的 Host。它不持有任何状态。
逻辑写在可测试的类 `McpServer` 里，`Program.Main` 只做参数/环境变量解析。

## 1. 传输

- stdio，换行分隔的 JSON-RPC 2.0 消息（MCP 规范的 stdio 传输）。每条消息一行，消息内不得含换行。
- **标准输出只能写 JSON-RPC 消息**；日志一律写标准错误。
- 配置：`AIROOM_URL`（默认 `http://127.0.0.1:8765`）、`AIROOM_TOKEN` 或 `AIROOM_TOKEN_FILE`。未显式指定时读数据目录的 `token`（Windows `%LOCALAPPDATA%\AIRoom\token`，Linux `$XDG_STATE_HOME/airoom/token`，macOS `~/Library/Application Support/AIRoom/token`），再回退旧的 `~/.airoom/token`。都读不到时，工具调用返回 `isError`，不得崩溃。
- **无会话、无握手。** 不实现 `initialize` / `notifications/initialized`，也不在请求之间保存协议版本、能力或客户端身份。每个请求都必须自描述。

## 2. 请求元数据

每个请求的 `params._meta` 必须包含下列字段（`params` 本身可以只含 `_meta`）：

| 键 | 类型 | 必需 | 说明 |
| --- | --- | --- | --- |
| `io.modelcontextprotocol/protocolVersion` | string | 是 | 本服务器只接受 `"2026-07-28"` |
| `io.modelcontextprotocol/clientCapabilities` | object | 是 | 客户端能力；本服务器不使用具体能力，但字段必须存在 |
| `io.modelcontextprotocol/clientInfo` | object | 否 | 客户端名称与版本，仅用于诊断 |

- 缺少必需字段或类型不对 → `-32602`（Invalid params）。
- 版本不是 `"2026-07-28"` → `-32022`（UnsupportedProtocolVersion），`error.data` 为 `{"supported":["2026-07-28"],"requested":"<请求值>"}`。
- 每个**结果**的 `_meta` 带 `io.modelcontextprotocol/serverInfo: {"name":"airoom","version":"0.1.0"}`。
- 每个结果必须带 `resultType`；本适配器只产生 `"complete"`，不产生 `"input_required"`。

## 3. 支持的方法

| 方法 | 行为 |
| --- | --- |
| `server/discover` | 返回 `resultType: "complete"`、`supportedVersions: ["2026-07-28"]`、`capabilities: {"tools":{"listChanged":false}}`、`_meta.serverInfo`、`instructions`、`ttlMs: 3600000`、`cacheScope: "public"` |
| `tools/list` | 返回 `resultType: "complete"`、`tools`（与 `schemas/tools.json` 逐字段一致，顺序也一致）、`ttlMs: 3600000`、`cacheScope: "public"`；不返回 `nextCursor` |
| `tools/call` | 见 §4；结果带 `resultType: "complete"` 与 `_meta.serverInfo` |
| 其他带 `id` 的请求 | 错误 `-32601`（Method not found） |
| 其他通知（无 `id`） | 忽略，不写任何输出 |

- `initialize`、`notifications/initialized`、`ping` 不属于 2026-07-28。收到 `initialize` 或 `ping` 一律按未知方法返回 `-32601`；`initialize` 的错误消息与 `error.data.supported` 要写明支持 `"2026-07-28"`，便于旧客户端给出可诊断的提示。本适配器**不**回退到旧握手（ADR-0015）。
- 不实现 `subscriptions/listen`：工具集合固定，`listChanged` 为 `false`。
- `tools/list` 不实现分页；请求里出现 `cursor` 时返回 `-32602`。

错误码：无法解析的行 → `-32700`（`id` 为 null）；结构不合法的请求 → `-32600`；`tools/call` 参数缺失或未知工具名 → `-32602`。

## 4. 工具调用

| 工具 | 转发到 | 参数 |
| --- | --- | --- |
| `room_observe` | `POST /observe` | 无 |
| `room_plan` | `POST /plan` | 原样转发（`steps`、`replace`、`plan_id`、`if_revision`） |
| `room_log` | `POST /log` | 原样转发（`text`） |

- 成功：`result = {"resultType":"complete","content":[{"type":"text","text":"<Host 返回的 JSON 原文>"}],"isError":false,"_meta":{"io.modelcontextprotocol/serverInfo":{"name":"airoom","version":"0.1.0"}}}`。
- Host 返回非 2xx：`isError = true`，`text` 为 Host 的错误体原文。
- 连接失败、超时（10 秒）、令牌缺失：`isError = true`，`text` 为一句可读的提示（例如“房间没有运行，请先启动 airoom-host”），不泄露令牌与堆栈。
- 未知工具名：协议错误 `-32602`。
- 计划被房间**拒绝**（`accepted=false`）不是错误：`isError = false`，Agent 读 `rejected` 自行修正。

## 5. 客户端配置示例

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

发布后可直接指向 `airoom-mcp` 可执行文件。客户端必须按 2026-07-28 发送 `_meta`；旧版客户端会收到 `-32601`。
