# Host 本地接口规格（v0.2，规范性文档）

Host（`airoom-host`）是常驻进程：持有一个 `World`，提供本地 HTTP 接口，负责持久化、事件出口、终端查看器。
Host 的逻辑写在可测试的类 `AirRoomHost` 里，`Program.Main` 只做参数解析并调用它。测试直接在进程内启动 `AirRoomHost`。

## 1. 启动参数

| 参数 | 说明 |
| --- | --- |
| `--help`、`-h` | 打印用法并以退出码 0 结束，不启动世界 |
| `--room <path>` | 必填。房间描述文件。加载后先用 `RoomValidator` 校验：`AirRoomHost.Start()` 抛 `ArgumentException`（消息列出全部问题），`Program` 据此打印并以退出码 2 结束 |
| `--port <n>` | 默认 8765。`0` 表示随机空闲端口，启动后在标准输出打印一行 `listening on http://127.0.0.1:{port}`（测试用） |
| `--data-dir <path>` | 用户数据目录（§1.1）。默认按平台选择；显式给出时以它为准 |
| `--portable` | 便携模式：数据目录为程序所在目录下的 `airoom-data/` |
| `--token-file <path>` | 默认 `<data>/token`。不存在则生成 32 字节随机数（64 位十六进制）并以仅当前用户可读的权限写入（类 Unix 为 0600） |
| `--state <path>` | 默认 `<data>/state/airoom-state.json` |
| `--no-persist` | 关闭世界快照持久化 |
| `--studio-scene <path>` | 配套的场景 JSON 路径。显式开启[无画面工作室](../../spec/studio.md)，默认关闭 |
| `--log-level <level>` | `info`（默认）或 `debug`；控制 `logs/` 下的滚动日志（operations §2） |
| `--diagnose [<path>]` | 生成脱敏诊断 zip（默认写入数据目录）后以退出码 0 结束，不启动世界（operations §3） |
| `--config <path>` | `WorldConfig` 的 JSON 覆盖，缺省项用默认值。`locale` 决定自动日志与计划拒绝详情的语言（`zh`/`en`/`ja`，默认 `zh`） |
| `--speed <x>` | 时钟倍速，默认 1。仅用于演示与测试，使用 `ScaledClock` |
| `--bystander` | 纯旁观模式 |
| `--view` | 终端查看器（§8） |
| `--mock-agent` | 内置的演示用随机 Agent（§9）。**不是产品功能** |
| `--mock-seed <n>` | 演示 Agent 的随机种子，仅与 `--mock-agent` 搭配使用，保证可复现 |
| `--webhook <url>` | 事件出口：向该 URL POST 事件（§6） |
| `--webhook-cmd <cmd>` | 事件出口：运行该命令，事件 JSON 从标准输入给入 |
| `--wake-cmd <cmd>` | Agent 唤醒：运行该命令，唤醒载荷从标准输入给入（`agent-wake.md`） |
| `--wake-interval-min <n>` | 心跳间隔，默认 12，最小 1 |
| `--wake-timeout-s <n>` | 单次唤醒超时，默认 60，最小 5 |
| `--wake-max-per-hour <n>` | 每小时唤醒上限，默认 60；0 表示不限制 |
| `--wake-min-gap-s <n>` | 两次唤醒的最小间隔，默认 10 秒 |

`AirRoomHost` 由 `HostOptions` 构造，`HostOptions` 的字段与上表一一对应，另有 `Clock`（`IClock`，测试注入 `ManualClock`）和 `Output`（`TextWriter`）。

### 1.1 数据目录与退出码

默认数据目录（详见 `operations.md` §1）：Windows `%LOCALAPPDATA%\AIRoom\`；Linux `$XDG_STATE_HOME/airoom`（未设置时 `~/.local/state/airoom`）；macOS `~/Library/Application Support/AIRoom/`。目录内：

| 路径 | 内容 |
| --- | --- |
| `token` | 房间令牌（仅当前用户可读） |
| `state/airoom-state.json` | 世界快照 |
| `logs/host-YYYYMMDD.log` | 按天滚动的日志，单文件 ≤ 5 MiB，保留 5 个 |
| `crashes/` | 崩溃摘要与 Windows minidump（最多 3 份，每份 ≤ 200 MiB） |
| `settings.json` | 用户设置（诊断包只携带脱敏副本） |
| `host.lock` | 单实例锁（PID、进程启动时间、房间 id） |

便携模式的数据目录是程序目录下的 `airoom-data/`，只能由用户显式用 `--portable` 或 `--data-dir` 启用；默认不写程序目录。

v0.1 的 `~/.airoom/token` 与当前目录的 `airoom-state.json` 在首次启动时读取并复制到新位置；旧文件保留不删，启动时打印一次迁移提示。读取旧令牌的客户端（Agent、MCP）仍可工作。

退出码：`0` 正常退出或 `--diagnose` 完成；`1` 未处理异常（日志与标准错误各一条，不向标准输出打印堆栈）；`2` 参数或房间错误；`3` 同一数据目录已有存活实例（等待 2 秒后仍存活，见 `operations.md` §7）。进程被杀留下的陈旧锁由下一次启动接管并提示日志目录。

## 2. 传输与安全（R-SEC）

- **R-SEC-1** 只监听回环地址（IPv4 `127.0.0.1`，以及 `localhost` 解析到的 IPv6 回环 `::1`）。不得监听 `0.0.0.0`、`::` 或任何外部地址。**不提供远程访问模式**（ADR-0013）。
- **R-SEC-2** 除 `GET /health` 外，所有端点需要 `Authorization: Bearer <token>`，用常量时间比较；缺失或错误 → 401。
- **R-SEC-3** 校验 `Host` 头：必须是 `127.0.0.1:{port}` 或 `localhost:{port}`，否则在鉴权前拒绝（防 DNS 重绑定）。应用层返回 403 `forbidden_host`；在按 Host 前缀过滤的监听器实现上（Linux 的托管 `HttpListener`），请求可能在进入应用层前被监听器以 404 拒绝，两者都合规。任何情况下，不合法 Host 都不得进入鉴权后的业务逻辑。
- **R-SEC-4** POST 的 `Content-Type` 必须是 `application/json`（允许带 charset），否则 415；请求体不得超过 64 KiB，否则 413。
- **R-SEC-5** 响应不带任何 CORS 头。
- **R-SEC-6** 令牌不得出现在日志、状态文件、错误消息里。
- **R-SEC-7** 不得执行任何来自请求内容的命令或代码；事件出口的命令由本机配置给出，事件内容只能通过标准输入传递，**不得拼接进命令行**。
- **R-SEC-8** 对外只暴露本表的端点。

## 3. 端点

| 方法与路径 | 说明 | 请求体 | 成功响应 |
| --- | --- | --- | --- |
| `GET /health` | 存活检查，**无需令牌** | — | 200 `{"ok":true,"version":"0.1.0"}` |
| `POST /studio/v1/observe` | 仅限实验模式。此模式仅开放健康检查、关闭和这两个新接口 | `{}` | 200 `StudioObservation` |
| `POST /studio/v1/decide` | 仅限实验模式。需令牌，串行处理一次选择 | `StudioRequest` | 200 `StudioReceipt` |
| `POST /observe` | 等同工具 `room_observe` | `{}`（可为空） | 200 `ObserveResult` |
| `POST /plan` | 等同工具 `room_plan` | `PlanRequest` | 200 `PlanResult`（计划被拒绝也是 200，`accepted=false`） |
| `POST /log` | 等同工具 `room_log` | `{"text":"..."}` | 200 `{"ok":true}` |
| `POST /observer` | 设置观察者在场。语义只有“当前是否有人在看屏幕”，不涉及身份、摄像头或视线追踪；给查看窗口、测试与 Unity 端使用 | `{"present":true}` | 200 `{"ok":true}` |
| `GET /events` | 取出并清空事件（给不使用 webhook 的集成与测试） | — | 200 `{"events":[...]}` |
| `GET /state` | 调试用：当前快照 | — | 200 `WorldSnapshot` |

`PlanRequest` 的字段：`steps`、`replace`，以及两个可选的加固字段：

- `plan_id`（1–64 字符，不含控制字符）：客户端生成的提交 id。第一次提交被接受后，重复的 id 返回第一次的结果，不会再次入队；重复 id 优先于 `if_revision`。被拒绝的 id 不缓存，可以重试。
- `if_revision`（整数）：取自 `ObserveResult.revision`。与当前 revision 不同时整份计划以 `stale_observe` 拒绝（HTTP 仍是 200，`accepted=false`）。

两者都在 `PlanResult` 里回显（`plan_id`、`revision`）。`ObserveResult.revision` 是单调递增的房间版本号。

未知路径 404；已知路径用了不支持的方法 405（`allow` 头列出可用方法）。

## 4. 错误体

```json
{"error":{"code":"unauthorized","message":"..."}}
```

| code | 状态码 |
| --- | --- |
| `bad_request`（JSON 无法解析、缺字段） | 400 |
| `unauthorized` | 401 |
| `forbidden_host` | 403 |
| `not_found` | 404 |
| `method_not_allowed` | 405 |
| `payload_too_large` | 413 |
| `unsupported_media_type` | 415 |
| `internal` | 500（消息里不得泄露堆栈、路径或令牌） |

## 5. 持久化

- 写快照的时机：每 30 秒；正常退出时（Ctrl+C / SIGTERM）；每次 `plan` 被接受后。
- 原子写：先写临时文件再替换，不得留下半个文件。
- 启动时若状态文件存在且 `RoomId` 与房间相同则导入；不同则把旧文件改名为 `.bak` 并以全新状态启动（打印警告）。文件损坏同样改名为 `.bak`，不得崩溃。
- 导入后调用一次 `World.AbandonPlan()`：角色状态、物件状态与生活记录保留，但停机前提交的计划不重放，世界时间直接对齐本地时钟（`world-core.md` R-TIME-4）。
- 状态文件带 `schema`（当前 `airoom.state/1`）。无法识别的 schema 与其他无法导入的文件同样处理：改名为 `.bak`、打印包含 schema 值的警告、以全新状态启动。没有 `schema` 的旧文件按当前格式读取。
- 快照含生活记录，不含令牌。

## 6. 事件出口

- **配置了事件出口**（`--webhook` 或 `--webhook-cmd`）：每个 tick 调 `World.DrainEvents()`（已含节流）并投递；此时 `GET /events` 总是返回空列表。
- **没有配置事件出口**：tick 不取事件，事件留在 World 里供 `GET /events` 取走。
- 配置了 `--webhook`：对每个事件 `POST` JSON（`application/json`），超时 5 秒，失败最多重试 2 次，之后丢弃；**不得阻塞 tick 线程**。
- 配置了 `--webhook-cmd`：对每个事件启动一次命令，事件 JSON 写入其标准输入；超时 5 秒则终止；同样不得阻塞。
- 事件 JSON 即 `WorldEvent`（`event`、`at`、`digest`）。
- 配置了 `--wake-cmd` 时，tick 也把同一批过滤后的事件交给唤醒缓冲；与 `--webhook*` 同时配置时两个消费者各自收到事件，互不阻塞。此时 `GET /events` 同样总是返回空列表。
- Agent 唤醒调度器复用同一套进程启动与标准输入方式（`CommandProcess`），规则见 `docs/spec/agent-wake.md`；唤醒载荷只含 `wake`/`at`/`events`/`truncated`，不含令牌。

## 7. 时钟与 tick

后台每 500 ms 调一次 `World.Tick()`。默认用 `SystemClock`；`--speed` 用 `ScaledClock`；测试注入 `ManualClock` 并手动调用 `AirRoomHost.TickOnce()`。

## 8. 终端查看器（`--view`）

输出重定向（不是终端）时按行追加，每次活动开始或结束打印一行；是终端时每 2 秒重绘一屏：模拟时间、位置与姿态、当前活动与剩余时间、队列、观察者在场与否、最近日志。纯展示，不得影响世界状态。

## 9. 内置演示 Agent（`--mock-agent`）

仅用于演示和压力测试。行为：每隔 `wake_min` 个**模拟**分钟（默认 10）醒来一次；若 AI 空闲，就从房间里随机挑 1–3 个可用步骤提交（使用某物件 10–40 分钟，或在沙发上休息，偶尔加一个 emote）；观察者在场且可走近镜头时，以很小的概率（默认 2%）提交 `approach_camera`。必须走与真实 Agent 相同的公共接口（`World.Observe/Plan`），**不得**直接改内部状态。随机数种子可通过 `--mock-seed` 指定，保证可复现。
