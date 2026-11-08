# Quickstart：10 分钟跑起一个会自己生活的房间

只需要 .NET 10 SDK；暂时不需要 Unity。下面的命令在仓库根目录执行。

## 1. 构建与自检

```bash
dotnet build AIRoom.sln -c Release
dotnet run --project tests/AIRoom.Tests -c Release -- --strict
```

最后一行应是 `N passed, 0 failed, 0 todo`。如果失败，先解决构建/测试，不要继续。

## 2. 启动 Host（带演示 Agent）

```bash
dotnet run --project src/AIRoom.Host -c Release -- \
  --room samples/rooms/studio_01.room.airoom.json \
  --mock-agent --speed 60 --view
```

- `--speed 60`：1 真实分钟 = 1 模拟小时，方便马上看到日夜变化。去掉它才是真实速度。
- `--view`：在终端显示角色当前活动；输出被重定向时按行追加，是终端时每 2 秒刷新。
- `--mock-agent`：仅用于演示/压力测试的随机 Agent，不是产品功能。
- 首次启动会在数据目录生成令牌并写入世界快照。默认数据目录：Windows `%LOCALAPPDATA%\AIRoom\`，Linux `$XDG_STATE_HOME/airoom`（默认 `~/.local/state/airoom`），macOS `~/Library/Application Support/AIRoom/`。目录里有 `token`、`state/airoom-state.json` 与 `logs/`（见 [`spec/host-api.md`](spec/host-api.md) §1.1）。
- v0.1 的 `~/.airoom/token` 与当前目录的 `airoom-state.json` 会在首次启动时复制到新位置并保留原文件，启动时会提示一次。
- 看到 `listening on http://127.0.0.1:8765` 即启动成功。保持这个终端开着。

## 3. 用 HTTP 看它、给它安排生活

另开一个终端。先读令牌。

PowerShell：

```powershell
$token = (Get-Content "$env:LOCALAPPDATA\AIRoom\token" -Raw).Trim()
$headers = @{ Authorization = "Bearer $token" }

# 看当前情况
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:8765/observe `
  -Headers $headers -ContentType application/json -Body '{}'

# 提交一个计划：坐在桌前 20 分钟
$plan = '{"steps":[{"type":"idle","posture":"sit","at":"desk_chair","duration_min":20}]}'
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:8765/plan `
  -Headers $headers -ContentType application/json -Body $plan
```

bash / curl：

```bash
# Linux/macOS 数据目录；Windows Git Bash 用 "$LOCALAPPDATA/AIRoom/token"
TOKEN=$(cat "${XDG_STATE_HOME:-$HOME/.local/state}/airoom/token" 2>/dev/null || cat "$HOME/Library/Application Support/AIRoom/token")
curl -s -X POST http://127.0.0.1:8765/observe \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" -d '{}'
curl -s -X POST http://127.0.0.1:8765/plan \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"steps":[{"type":"idle","posture":"sit","at":"desk_chair","duration_min":20}]}'
```

计划被拒绝时 HTTP 仍是 200，返回 `"accepted": false` 和 `rejected[]` 原因；按原因修改后重试。完整端点与错误体见 [`spec/host-api.md`](spec/host-api.md)。

## 4. 接自己的 Agent（MCP）

`airoom-mcp` 是一个很薄的 stdio 适配器，把三个工具转发给已经运行的 Host。先构建：

```bash
dotnet build src/AIRoom.Mcp -c Release
```

在支持 **MCP 2026-07-28** 的客户端里配置（路径按本机替换）：

```json
{
  "mcpServers": {
    "airoom": {
      "command": "dotnet",
      "args": ["<仓库路径>/src/AIRoom.Mcp/bin/Release/net10.0/airoom-mcp.dll"],
      "env": {
        "AIROOM_URL": "http://127.0.0.1:8765",
        "AIROOM_TOKEN_FILE": "<数据目录>/token"
      }
    }
  }
}
```

再给 Agent 接入生活指引提示词，例如 [`samples/prompts/life_guide.zh.md`](../samples/prompts/life_guide.zh.md) 或英文版。工具定义只有三个：`room_observe`、`room_plan`、`room_log`；客户端每个请求必须自带 `_meta`。旧版客户端会收到 `-32601`，这是规格行为，不是故障；协议细节见 [`spec/mcp-shim.md`](spec/mcp-shim.md)。

没有现代客户端时，可以直接用标准输入手动验证：

```bash
dotnet src/AIRoom.Mcp/bin/Release/net10.0/airoom-mcp.dll
```

然后逐行输入（委托给支持 JSON-RPC 的工具生成也可以）：

```json
{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}
```

## 5. 定时唤醒（参考客户端）

早期版本没有内置唤醒调度器。推荐直接用仓库里的参考客户端 `airoom-agent`：它完成 `observe → plan → log` 循环，自动管理 `plan_id` 与 `if_revision`、重试 `stale_observe`，并按 `next_wake_hint_min` 休眠（不是固定网格）。客户端契约见 [`spec/agent-client.md`](spec/agent-client.md)。

构建：

```bash
dotnet build src/AIRoom.Agent -c Release
```

运行（默认 DeepSeek；任何 OpenAI Chat Completions 兼容端点都可以）：

```bash
export DEEPSEEK_API_KEY=...        # PowerShell: $env:DEEPSEEK_API_KEY = "..."
dotnet run --project src/AIRoom.Agent -c Release -- \
  --duration-min 120 --out ./airroom-agent-run
```

`--once` 只跑一次，`--help` 看全部参数。启动前先按第 1 节启动 Host；客户端会读取数据目录的 `token`（Windows `%LOCALAPPDATA%\AIRoom\token`），旧的 `~/.airoom/agent-token` 与 `~/.airoom/token` 仍可作为回退。每次唤醒写入 `wakes.jsonl`，原始响应在 `raw/`。

Host 也可以主动唤醒 Agent（v0.2）。给 Host 加 `--wake-cmd`，命令只跑一轮决策并退出，唤醒载荷（JSON）从标准输入给入：

```bash
dotnet run --project src/AIRoom.Host -c Release -- \
  --room samples/rooms/studio_01.room.airoom.json \
  --wake-cmd 'your-agent-cli --one-turn'
```

事件、观察者变化与心跳会合并成一次唤醒；默认心跳 12 分钟、单次超时 60 秒、每小时最多 60 次、两次至少间隔 10 秒，可用 `--wake-interval-min`、`--wake-timeout-s`、`--wake-max-per-hour`、`--wake-min-gap-s` 调整。Agent 收到载荷后仍应先 `POST /observe` 再决定是否 `POST /plan`；载荷不是权威状态。完整规则见 [`spec/agent-wake.md`](spec/agent-wake.md)。

如果只想保留最小轮询，仓库里还有两个示例脚本。它们**不做**合并、限流、退避、hint 休眠、幂等或 stale 处理，只适合验证链路。

bash：

```bash
AGENT_CMD='your-agent-cli --one-turn' \
INTERVAL_MIN=12 \
PROMPT_FILE=samples/prompts/life_guide.en.md \
bash samples/scripts/wake-loop.example.sh
```

PowerShell：

```powershell
$env:AGENT_CMD = 'your-agent-cli --one-turn'
.\samples\scripts\wake-loop.example.ps1 `
  -IntervalMin 12 -PromptFile samples\prompts\life_guide.en.md
```

`AGENT_CMD` 必须是你自己的、能非交互地跑完一轮并读取标准输入的 Agent 命令。房间内容永远不会拼进这条命令行。

## 6. 停止与重启

在 Host 终端按 `Ctrl+C`。正常退出会保存状态；下次带同一个 `--room` 启动会接着过。想看全新的一天，换一个 `--state` 路径或加 `--no-persist`。

常用开关：

| 开关 | 作用 |
| --- | --- |
| `--port 0` | 随机端口；启动行会打印实际端口 |
| `--bystander` | 纯旁观模式：Agent 看不到观察者与机位 |
| `--speed <x>` | 模拟时间倍速 |
| `--no-persist` | 不写状态文件 |
| `--data-dir <path>` | 指定数据目录（默认按平台） |
| `--portable` | 数据写到程序目录下的 `airoom-data/` |
| `--token-file <path>` | 指定令牌文件 |
| `--log-level debug` | 记录每个请求与更多诊断信息 |
| `--diagnose [<zip>]` | 生成脱敏诊断包后退出，不发车 |

## 7. 命令行全链路（Agent / 自动验收）

`airoom-edit` 除了改项目，还能完成**导出 → 安装 → 播放**，不需要打开 UI。播放器需要先有 Unity 构建（`AIRoomPlayer.exe`）；CLI 会先在自身目录、再在仓库构建输出里查找它，也可以用 `--player` 指定。

```bash
dotnet build src/AIRoom.Edit -c Release

# 1. 导出确定性包（--out 是目录时写成 <id>-<version>.airoom）
dotnet run --project src/AIRoom.Edit -c Release -- export \
  --project <项目目录> --out ./out/room.airoom

# 2. 安装到本机库（默认 %LOCALAPPDATA%\AIRoom\library）
dotnet run --project src/AIRoom.Edit -c Release -- install ./out/room.airoom

# 3. 播放并在 10 秒后自动结束；返回 JSON 里 ready=true、stopped=duration
dotnet run --project src/AIRoom.Edit -c Release -- play <id> --seconds 10
```

- 每个命令只向标准输出写一个 JSON 对象；退出码 `0` 成功、`1` 被拒绝、`2` 用法错误。
- `export` 先检查作者设置、房间、场景与表演 clip，失败不留下包文件；它不拿会话锁，编辑器开着也能导出。
- `play` 只把令牌文件路径交给 Host/Player，不读取内容；`--seconds` 到时结束，`--surface window|pet|wallpaper` 选呈现面。
- 样例项目 `samples/projects/studio_01` 的表演引用了只存在于作者编辑器里的 clip id；直接导出会得到 `clip_preflight_failed`。先在编辑器里补齐或移除这些表演，或使用没有 `performances` 的项目。

## 8. 排错

- **401**：令牌不对。确认阅读的是数据目录里的 `token`（Windows `%LOCALAPPDATA%\AIRoom\token`）与 Host 用的是同一个 `--token-file`，且请求头是 `Authorization: Bearer <token>`。
- **退出码 3**：同一数据目录已有 Host 在运行。关掉旧实例，或给新实例换一个 `--data-dir`。上次异常退出留下的锁会被自动接管，并提示日志目录。
- **想看日志或报问题**：日志在数据目录的 `logs/`；`--diagnose` 生成一个不含令牌与主目录路径的本地 zip，手工发出去即可，Host 不会上传它。
- **端口占用**：换 `--port 8766`，同时改 `AIROOM_URL`。
- **房间启动失败**：Host 以退出码 2 结束，标准错误会列出全部校验问题；先用示例房间确认环境。
- **MCP 没反应**：先确认 Host 在运行；MCP 不会自己启动 Host。stdout 只出现 JSON-RPC 行，日志在 stderr。
- **Agent 不调用工具**：确认客户端支持 2026-07-28，并把生活指引提示词作为系统提示或会话起始内容交给它。

