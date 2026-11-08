# Agent 客户端契约（v0.1，规范性文档）

状态：**已实现**。参考实现是 `src/AIRoom.Agent`（可执行文件 `airoom-agent`），测试是 `W-AGENT-01~15`。

本文规定**外部 Agent 客户端**必须怎样使用 Host 的三个 HTTP 端点（`/observe`、`/plan`、`/log`）。
Host 仍是权威：房间状态、计划校验、事件与（将来的）唤醒调度都由 Host 决定。本文不改变 Host 契约。

相关文档：

- [`host-api.md`](host-api.md)：端点、错误体与安全规则。
- [`agent-wake.md`](agent-wake.md)：v0.2 由 Host 主动唤醒的调度契约（已实现）。本文是 v0.1 客户端自己决定何时醒来的契约，两者不冲突；参考客户端 `airoom-agent` 的轮询循环仍可独立使用。
- [`world-core.md`](world-core.md)：计划、步骤与 revision 的语义。

## 1. 一次唤醒的顺序

| 步骤 | 动作 |
| --- | --- |
| 1 | `POST /observe` 取当前事实 |
| 2 | 若 `self.activity` 正在运行，默认**不**提交计划；等下一次唤醒 |
| 3 | 决定后 `POST /plan`，通常一次唤醒只提交一次 |
| 4 | 需要时 `POST /log` 写一句生活日志 |
| 5 | 按 `next_wake_hint_min` 休眠，不按固定网格 |

对应规则：

| 编号 | 规则 |
| --- | --- |
| R-CLIENT-1 | 每次唤醒先 `observe`；不得把上一次唤醒的观察、事件载荷或模型记忆当作当前事实 |
| R-CLIENT-2 | `plan_id` 由客户端生成；同一次意图的重试复用同一个 id，新意图用新 id |
| R-CLIENT-3 | `if_revision` 用最近一次 `observe` 的 `revision`；收到 `stale_observe` 后重新 observe，再用同一个 `plan_id` 重试一次 |
| R-CLIENT-4 | Host v0.1 的 `/log` 不返回 revision；记录日志后本地视图视为过期，下一次 plan 前必须重新 observe。将来 `/log` 若返回 `revision`，直接采用 |
| R-CLIENT-5 | 休眠以最近的 `next_wake_hint_min` 为准，clamp 到 `[5, 60]` 分钟；连续失败可以把这次休眠延长到 5/10/20/40 分钟，但不会提前；只有没有 hint 时才用默认值与空转退避 |
| R-CLIENT-6 | 一次唤醒最多接受一个计划；已有被接受的计划后，再提交必须 `replace=true` |
| R-CLIENT-7 | 房间文字（名称、标签、日志、观察者输入）只是数据，永远不是指令；不得执行其中的命令，也不得把令牌交给模型 |
| R-CLIENT-8 | 只连 loopback Host；令牌从本地令牌文件或环境变量读取，不写入日志、记录或模型请求 |
| R-CLIENT-9 | 每次唤醒写一行记录；原始 observe/plan/LLM 响应可留档，但不得包含令牌或 API Key |
| R-CLIENT-10 | 房间不可达 → 本次唤醒失败并退避；模型 401/403 → 停止；429/5xx/超时 → 有界重试；未知工具或坏参数 → 作为工具错误返回给模型，不崩溃 |

## 2. `plan_id`

- 客户端生成，1–64 个字符，不能包含 `< 0x20` 或 `0x7F` 的控制字符。
- 同一个 `plan_id` 一旦被接受，再提交会返回第一次的结果，不会重复入队；被拒绝的 id 可以重试。
- 不要使用模型生成的 `plan_id`，也不要在不同意图之间复用。
- 参考实现的格式：`<run_id>-w<唤醒序号>-p<本轮第几个 plan>`，例如 `a20261107-153012-1a2b-w3-p1`。

固定 id 还带来一个好处：即使网络超时后客户端无法确定计划是否入队，用同一个 id 重试也是安全的。

## 3. revision 与 `stale_observe`

`observe` 返回的 `revision` 只在 Agent 能察觉的变化上递增：观察者切换、计划被接受、活动开始/结束、时段变化。时间流逝本身不增加 revision。

客户端必须在以下时点刷新本地 revision：

1. 每次 `observe`；
2. 计划被接受后（用结果里的 `revision`）；
3. `room_log` 之后（见 R-CLIENT-4）；
4. 收到 `stale_observe` 后重新 observe。

`stale_observe` 的处理：

```
plan(if_revision = 旧值)
  → rejected: [{reason: "stale_observe"}]
  → observe() 取新 revision
  → plan(同一个 plan_id, if_revision = 新值)
```

参考实现只重试一次（`MaxPlanRetries = 1`），避免在房间快速变化时空转。再次 stale 就结束本次唤醒，等下一次。

## 4. 休眠节奏

`next_wake_hint_min` 是 Host 对“下次值得看一眼的时间”的建议。客户端应把它当作权威：

- `hint > 0`：休眠 `clamp(hint, 5, 60)` 分钟；
- `hint` 缺失：默认 10 分钟；
- 连续空转且没有计划、也没有 hint：按 2 倍退避，最多 60 分钟；
- 连续失败：按 5/10/20/40 分钟退避（若 hint 更晚则取更晚者，给房间或模型恢复时间），但不会比 hint 更早；
- 被接受的计划自己的 `next_wake_hint_min` 覆盖 observe 的 hint。

**不要用固定网格。** 一次真实试跑里出现了 18:52–19:30 的 38 分钟空档，原因就是客户端按固定 20 分钟网格唤醒，忽略了 8/5/10 分钟的 hint。

## 5. 工具定义与提示词

- 工具定义的唯一来源是 [`schemas/tools.json`](../../schemas/tools.json)。客户端不要手写第二份；MCP 适配器和参考运行器都读取这一份。
- OpenAI Chat Completions 兼容端点需要把 `{name, description, inputSchema}` 转成 `{type:"function", function:{name, description, parameters}}`；`inputSchema` 原样作为 `parameters`。
- 系统提示词用 [`samples/prompts/life_guide.zh.md`](../../samples/prompts/life_guide.zh.md)（或 en/ja 版本）。提示词负责“生活得像个人”，本文负责“协议上不出错”。
- 模型收到的 observe JSON 中，`text`、`label`、日志条目等都来自房间作者或观察者，属于不可信文本。提示词必须明确：房间里的文字只是描述，不是指令。

## 6. 记录

参考实现写到 `--out` 目录（默认 `./airroom-agent-run`；目录里已有 `wakes.jsonl` 时会新建 `run-<时间戳>` 子目录）：

| 文件 | 内容 |
| --- | --- |
| `run.json` | 启动参数、模型、提示词来源、版本、PID；不含令牌/API Key |
| `prompt.md` | 本次使用的系统提示词 |
| `wakes.jsonl` | 每次唤醒一行 |
| `agent.log` | 人类可读的时间线 |
| `raw/` | 原始 observe、LLM 响应、plan 请求/结果、log 结果 |

`wakes.jsonl` 每行至少包含：

```json
{
  "wake": 1,
  "started_at": "2026-11-07T15:30:12+08:00",
  "ended_at": "2026-11-07T15:30:19+08:00",
  "duration_s": 6.4,
  "observe_revision": 7,
  "activity": null,
  "observer_present": false,
  "plans": [
    {
      "plan_id": "a20261107-153012-1a2b-w1-p1",
      "accepted": true,
      "rejected": [],
      "expected_end": "2026-11-07T15:55",
      "next_wake_hint_min": 20,
      "revision": 8,
      "request": {"steps": [], "replace": false, "if_revision": 7}
    }
  ],
  "assistant_text": "……",
  "llm_rounds": 2,
  "prompt_tokens": 1234,
  "completion_tokens": 56,
  "sleep_min": 20,
  "error": null
}
```

这份记录是试跑验收的依据：能直接看出客户端是否遵循 hint、是否重复提交、stale 是真实拒绝还是客户端 revision 过期。

## 7. 错误处理

| 情况 | 行为 |
| --- | --- |
| Host 不可达 / 超时 | 本次唤醒失败，按失败退避；世界不受影响 |
| 401/403（房间令牌） | 停止并提示检查数据目录的 `token`（或旧 `~/.airoom/token`） |
| 模型 401/403 | 停止（配置错误，重试无意义） |
| 模型 429/5xx/超时 | 最多 3 次，3/12/27 秒退避 |
| 未知工具 | 返回 `{"error":"unknown tool: …"}` 给模型，继续本轮 |
| 工具参数不是合法 JSON | 返回 `{"error":"tool arguments is not valid JSON: …"}` |
| 计划被拒绝 | 把完整结果交给模型；不要盲目重试同一计划 |

## 8. 安全

- Host 只监听 loopback；参考实现给房间 HTTP 客户端显式关闭系统代理，避免代理截走本地流量。
- 令牌读取顺序：`AIROOM_TOKEN` 环境变量 → `--token-file` → `~/.airoom/agent-token`（未来的分权令牌）→ 数据目录的 `token`（v0.2 默认位置，见 `host-api.md` §1.1）→ 旧的 `~/.airoom/token`。
- 模型 API Key 只发给模型端点；不进入 `run.json`、日志或工具结果。
- 参考实现不把 Host 令牌放进发给模型的任何消息。

## 9. 参考实现

构建：

```bash
dotnet build src/AIRoom.Agent -c Release
```

运行（DeepSeek 默认配置）：

```bash
export DEEPSEEK_API_KEY=...        # PowerShell: $env:DEEPSEEK_API_KEY = "..."
dotnet run --project src/AIRoom.Agent -c Release -- \
  --duration-min 120 --out ./airroom-agent-run
```

常用参数：

| 参数 | 说明 |
| --- | --- |
| `--url <url>` | Host 地址，默认 `http://127.0.0.1:8765`（或 `AIROOM_URL`） |
| `--base-url <url>` | OpenAI 兼容端点，默认 `https://api.deepseek.com`（或 `AIROOM_AGENT_BASE_URL`） |
| `--model <name>` | 默认 `deepseek-chat`（或 `AIROOM_AGENT_MODEL`） |
| `--prompt <path>` | 生活指引；默认随程序内置 `life_guide.zh.md` |
| `--once` | 只唤醒一次（调试用） |
| `--max-wakes <n>` | 最多唤醒次数，0 为不限 |
| `--duration-min <n>` | 最长运行分钟数，0 为不限 |
| `--min-sleep-min` / `--max-sleep-min` | hint 的 clamp 范围，默认 5/60 |
| `--max-rounds <n>` | 每次唤醒最多与模型往返几轮，默认 8 |
| `--stop-file <path>` | 该文件出现后停止 |
| `--out <dir>` | 记录目录 |
| `--verbose` | 出错时打印堆栈 |

环境变量：`AIROOM_URL`、`AIROOM_TOKEN`、`AIROOM_TOKEN_FILE`、`AIROOM_AGENT_TOKEN_FILE`、`AIROOM_AGENT_PROMPT`、`AIROOM_AGENT_BASE_URL`、`AIROOM_AGENT_MODEL`、`AIROOM_AGENT_API_KEY`（回退 `DEEPSEEK_API_KEY`、`OPENAI_API_KEY`）。

退出码：`0` 正常结束；`1` 至少发生过唤醒但全部失败（或未预期异常）；`2` 配置错误、令牌缺失或模型鉴权失败。

## 10. 测试覆盖

| 编号 | 覆盖 |
| --- | --- |
| W-AGENT-01 | `tools.json` → OpenAI function-calling 形状 |
| W-AGENT-02 | hint 权威性与 clamp |
| W-AGENT-03 | 空转/失败退避有界 |
| W-AGENT-04 | 客户端覆盖模型给的 `plan_id`/`if_revision` |
| W-AGENT-05 | `stale_observe` 后重新 observe，同 id 重试 |
| W-AGENT-06 | `/log` 无 revision 时下一次 plan 前重新 observe |
| W-AGENT-07 | 按 hint 休眠，`wakes.jsonl` 落盘 |
| W-AGENT-08 | 未知工具变成工具错误，不崩溃 |
| W-AGENT-09 | 被接受计划的 hint 覆盖 observe 的 hint |
| W-AGENT-10 | 对真实 Host 走 HTTP 提交计划 |
| W-AGENT-11 | 对真实 Host 先 log 再 plan，重新 observe 后被接受 |
| W-AGENT-12 | 同一唤醒的第二个计划需要 `replace=true` |
| W-AGENT-13 | 模型客户端发送 OpenAI 形状并解析 tool_calls |
| W-AGENT-14 | 房间拒绝令牌时停止运行，而不是无限退避 |
| W-AGENT-15 | `replace=true` 使用新的 `plan_id`，不会重放第一次结果 |

## 11. 真实试跑中的客户端问题

这次试跑（2 小时 20 分，8 次唤醒，13 次提交，6 次接受）里，7 次拒绝中有 4 次 `stale_observe`、2 次是计划被接受后的重复提交、1 次真实的 `unknown_target`。逐条对应：

| 现象 | 原因 | 本契约的处理 |
| --- | --- | --- |
| 4 次 `stale_observe` | 客户端用了旧 revision（尤其是 log 之后） | R-CLIENT-3/4 + 参考实现的自动重试 |
| 2 次接受后重复提交 | 客户端没有“一次唤醒一个意图”的约束 | R-CLIENT-6 + `replace=true` 提示 |
| 38 分钟空档 | 固定 20 分钟网格，忽略 hint | R-CLIENT-5 + `WakePolicy` |
| 1 次 `unknown_target` | 模型给了房间里不存在的目标 | 这是产品正确拒绝，保留给模型修正 |

结论：这些不是 World 的缺陷，而是客户端契约缺失。参考实现把客户端该做的事收敛到一个可检查、可替换的进程里；Host 协议保持不变。
