# Agent 创作与全链路接口规格（v0.1，规范性文档）

可执行规格：`tests/AIRoom.Tests/AuthoringTests.cs` 中的 `E-AI-*` 测试与 `tests/AIRoom.Tests/CliPipelineTests.cs` 中的 `E-CLI-*` 测试。实现：`src/AIRoom.Editing/Authoring/`（计划与执行器）与 `src/AIRoom.Edit/`（CLI `airoom-edit`）。决策背景见 ADR-0025。

本文描述**编辑期的 Agent 创作接口**：外部 Agent 像作者一样改项目，并能完成导出、安装、启动播放的整条验收链。它与运行时 Agent 接口（`room_observe` / `room_plan` / `room_log`，ADR-0003）是两套权限：运行时 Agent 在房间里生活，创作接口让外部 Agent 像作者一样改项目。两者不共享端点、令牌或进程。

## 1. 边界

- **只走命令层。** 每个计划操作映射到既有的 `IEditCommand` / `ISceneCommand` / `IProjectCommand`。执行器不直接改 DTO 字段，计划不能表达“直接写 JSON”。
- **纯数据。** 计划是 JSON，不包含脚本、路径通配、网络地址或 LLM 提示。CLI 不访问网络、不读取 Host 令牌、不调用任何模型。
- **只改两个文档。** 计划只能影响 `room.airoom.json` 与 `scene.airoom.json`（以及 `manifest.airoom.json` 指定的房间文件）。manifest、资产文件、`.airoom-editor/` 下的其他数据都不写。
- **资产只读。** 计划可以引用项目内已有的模型、VRM、音频与 clip id，但不能导入、删除或移动文件。文件系统操作由作者或单独的导入流程负责。
- **导出、安装与播放是文件/进程操作。** `export` 只读项目并写出一个包文件；`install` 把包复制进本机库；`play` 启动本机的 Host 与 Unity Player。三者不改变房间文档语义，也不绕过命令层与包的校验。
- **播放不读令牌。** `play` 只把 `--token-file` 路径交给 Host 与 Player；令牌文件由 Host 首次启动时创建并持有，CLI 从不读取其内容。

## 2. CLI

```
airoom-edit ops
airoom-edit apply --project <dir> --plan <file> [--dry-run] [--allow-invalid]
airoom-edit export --project <dir> --out <file|dir>
airoom-edit install <package> [--library <dir>]
airoom-edit play <id> [--version <v>] [--library <dir>]
                 [--surface window|pet|wallpaper] [--seconds <n>] [--ready-delay <s>]
                 [--language <lang>] [--host <exe>] [--player <exe>]
airoom-edit play --package <dir> [其余选项同上]
```

- `ops`：以 JSON 输出操作词汇表（每个操作的名称、说明与必需字段）。这是机器可读的唯一来源，与执行器共用同一张表。
- `apply`：读取计划，打开项目，执行并（默认）落盘。
  - `--dry-run`：完整执行与校验，但不写任何文件；结果里 `dry_run` 为 true、`wrote` 为空。
  - `--allow-invalid`：允许计划**引入新的**校验错误后仍然落盘。只用于作者调试，Agent 不应使用。
- `export`：按 `package-format.md` 从项目生成确定性 `.airoom`。`--out` 是已存在的目录时写成 `<id>-<version>.airoom`；父目录不存在时创建。生成前依次检查 `settings.airoom.json`、房间、场景与表演 clip，任何一项失败都不写包文件。
- `install`：校验 `.airoom` 并安装到本机库，默认 `%LOCALAPPDATA%\AIRoom\library`（与 Shell 相同），`--library` 可改。同 id + 版本已存在时返回 `already_installed`，不会覆盖。
- `play`：从库（`<id>` 与可选 `--version`）或未压缩包目录（`--package`）启动与 Shell 相同的 Host + Unity Player。
  - `--seconds <n>`：READY 后计时，到时结束并返回，用于 Agent 自动验收；省略时等 Player 退出或 Ctrl+C。
  - `--ready-delay <s>`：判定 READY 前 Player 必须存活的秒数（默认 2）。
  - `--surface` 默认 `window`；`--language` 省略时跟随系统；`--host` / `--player` 覆盖可执行文件查找。
  - Player 的控制台输出转发到 CLI 的标准错误（带 `player:` 前缀）；Unity 自身日志仍写 `-logFile`。CLI 的标准输出因此始终只有结果 JSON。
- 标准输出只写一个 JSON 对象；诊断信息写标准错误。标准输出编码为 UTF-8。
- 退出码：`0` 成功（含 dry-run 与按时结束的 play）；`1` 计划、项目或包被拒绝（结果里 `ok` 为 false）；`2` 用法错误（未知子命令/选项、缺少必需参数）。

## 3. 计划格式

```json
{
  "schema": "airoom.edit-plan/0.1",
  "description": "optional human note",
  "operations": [
    { "op": "add_zone", "zone": { "id": "reading", "label": "阅读角" } },
    { "op": "add_object", "object": { "id": "lamp", "type": "lamp", "zone": "reading" } },
    { "op": "set_object_zone", "object_id": "lamp", "zone_id": "reading" }
  ]
}
```

- `schema` 必填且必须逐字等于 `airoom.edit-plan/0.1`；缺失 → `invalid_plan`，不匹配 → `unsupported_schema`。
- `operations` 至少一项（`empty_plan`）。
- 字段名使用 snake_case，与项目文件一致；payload 直接复用 Core 的 DTO（`ZoneDef`、`ObjectDef`、`AnchorDef`、`AffordanceDef`、`CameraDef`、`StartDef`、`SceneInstance`、`SceneLight`、`SceneEnvironment`、`AmbientAudioDef`、`EffectAudioDef`、`PerformanceDef`、`CueDef`、`MaterialOverrideDef`）。
- 未列出的字段忽略；未知 `op` → `unknown_op`；缺少必需字段 → `missing_field`（消息里带字段名）。
- **可选字段与“清空”**：`remove_camera` 省略 `camera_id` 表示移除主镜头；`set_object_zone` 省略 `zone_id` 表示清除物件区域；`set_object_node` 省略/空 `node_id` 表示解绑；`reparent` 省略/空 `parent_id` 表示提到根；`set_camera_role` 的 `role` 必填但允许空串（清除角色）。
- **实例默认变换**：`add_instance` / `add_object_with_instance` 的 `instance` 省略 `pos`、`rot_euler_deg`、`scale` 时，创作层补成 `[0,0,0]`、`[0,0,0]`、`[1,1,1]`，再交给命令层（命令层本身要求三者齐全）。

## 4. 操作词汇表

| `op` | 必需字段 | 映射命令 | 说明 |
| --- | --- | --- | --- |
| `add_zone` | `zone` | `AddZone` | 追加区域 |
| `remove_zone` | `id` | `RemoveZone` | 删除未被引用的区域 |
| `add_object` | `object` | `AddObject` | 追加物件，不绑定场景实例 |
| `remove_object` | `id` | `RemoveObject` | 删除未被引用的物件 |
| `add_object_with_instance` | `object`、`instance` | `AddObjectWithInstance` | 物件与实例一次原子添加；`object.node` 未写时设为实例 id；实例可省略变换 |
| `rename_id` | `kind`、`id`、`new_id` | `RenameId` | `kind` 为 `zone` 或 `object`；同步改写全部引用 |
| `set_object_zone` | `object_id` | `SetObjectZone` | `zone_id` 可选 |
| `add_anchor` | `object_id`、`anchor` | `AddAnchor` | 追加锚点 |
| `set_anchor` | `object_id`、`anchor` | `SetAnchor` | 按 id 原地替换锚点 |
| `remove_anchor` | `object_id`、`anchor_id` | `RemoveAnchor` | 删除未被引用的锚点 |
| `move_anchor` | `object_id`、`anchor_id`、`pos` | `MoveAnchor` | `pos` 为三个浮点数 |
| `set_affordance` | `object_id`、`affordance` | `SetAffordance` | 按 verb 追加或原地替换 |
| `remove_affordance` | `object_id`、`verb` | `RemoveAffordance` | 删除 affordance |
| `set_state_definition` | `object_id`、`key`、`values` | `SetStateDefinition` | 定义状态允许值 |
| `set_initial_state` | `object_id`、`key`、`value` | `SetInitialState` | 设置初始状态 |
| `set_camera` | `camera` | `SetCamera` | 按 id 新增或替换机位 |
| `remove_camera` | 无 | `RemoveCamera` | `camera_id` 可选；省略时移除主镜头 |
| `set_start` | `start` | `SetStart` | 设置起始点 |
| `add_instance` | `instance` | `AddInstance` | 追加场景实例；实例可省略变换 |
| `remove_instance` | `id` | `RemoveInstance` | 删除未被引用的实例 |
| `set_transform` | `id`、`pos`、`rot_euler_deg`、`scale` | `SetTransform` | 三个数组各三个浮点数 |
| `set_visible` | `id`、`visible` | `SetVisible` | `visible` 为布尔值 |
| `set_instance_role` | `id`、`role` | `SetInstanceRole` | 设置为 `room_shell` 或 `floor`，空字符串清除角色 |
| `set_object_node` | `object_id` | `SetObjectNode` | `node_id` 可选；空表示解绑 |
| `reparent` | `id` | `Reparent` | `parent_id` 可选；空表示根 |
| `set_material_override` | `id`、`material_overrides` | `SetMaterialOverride` | 整体替换材质覆盖 |
| `add_light` | `light` | `AddLight` | 追加灯光 |
| `set_light` | `light` | `SetLight` | 按 id 原地替换灯光 |
| `remove_light` | `id` | `RemoveLight` | 删除灯光 |
| `set_environment` | `environment` | `SetEnvironment` | 整体替换环境 |
| `add_audio` | 无（见下） | `AddAudio` | `ambient` 与 `effect` 必须**恰好给一个** |
| `update_audio` | `id` | `UpdateAudio` | `ambient` 与 `effect` 必须**恰好给一个**；不能改 id |
| `remove_audio` | `id` | `RemoveAudio` | 删除环境音或音效 |
| `set_performance` | `performance` | `SetPerformance` | 按 id 新增或原地替换 |
| `remove_performance` | `id` | `RemovePerformance` | 删除表演 |
| `rename_clip` | `id`、`new_id` | `RenameClip` | 改写表演层里所有 clip 引用 |
| `set_camera_role` | `camera_id`、`role` | `SetCameraRole` | `role` 可为空串以清除 |
| `add_cue` | `cue` | `AddCue` | 追加机位 cue |
| `set_cue` | `cue` | `SetCue` | 按 id 原地替换，保持声明顺序 |
| `remove_cue` | `id` | `RemoveCue` | 删除 cue |

命令的前置条件、错误原因码与撤销语义完全继承 `editor-model.md` §2 与 `audio.md` §4：例如重复 id 是 `duplicate_id`，引用未解除是 `referenced`，目标不存在是 `unknown_target`。

## 5. 原子性、校验与失败

- **顺序执行。** 操作按数组顺序执行；后一个操作看得到前一个的结果。
- **整体失败。** 任一操作抛 `EditException` → 整个计划失败（`error: op_failed`），执行器丢弃工作副本，输入的房间与场景不变，CLI 不写文件。结果中的 `operations[]` 保留失败项及其 `reason`、`message`。
- **校验闸门。** 全部操作成功后，对结果跑 `ProjectDocument.Validate()`：
  - 计算执行前的基线校验；
  - 计划不得**引入新的**错误。`room_problems` 按字符串比较，`scene_issues` 按 `(code, path, message, severity)` 比较；
  - 新错误存在且未给 `--allow-invalid` → 失败（`error: invalid_result`），不写文件；
  - 警告与已有错误只报告，不阻止。
- **输入不变。** 执行器永远在 `RoomCloner.Room` / `SceneCloner.Scene` 的深拷贝上工作；即使失败，调用方传入的 DTO 也不会被修改。

## 6. 落盘

- 成功且非 dry-run 时，房间与场景分别经 `RoomCanonicalizer.Normalize` / `SceneCanonicalizer.Normalize`，再按 `json-conventions.md` 序列化：snake_case、两个空格缩进、LF、省略 null。
- 序列化文本与磁盘现有文本逐字节比较；相同则跳过该文件（`wrote` 不列出）。
- 先为所有需要写的文件创建临时文件；再依次原子替换。第二个替换失败时，用原文本恢复第一个，并返回 `error: write_failed`。
- 不写 manifest、不写 `.airoom-editor/` 下的其他文件、不删除任何文件。
- 房间路径来自 `manifest.airoom.json` 的 `entry.room`（缺失时 `room.airoom.json`）；场景固定为 `scene.airoom.json`，缺失时以默认环境创建。

## 7. 并发锁

- 锁文件：`<project>/.airoom-editor/session.lock`。
- 编辑器打开项目后、`airoom-edit apply` 全过程中，都以 `FileStream`（`FileMode.OpenOrCreate`、`FileAccess.ReadWrite`、`FileShare.None`）持有它。
- 拿不到锁 → CLI 返回 `project_locked`；编辑器显示 `editor.project.locked` 并放弃打开。
- **不删除锁文件。** 关闭时只释放文件句柄。残留的空文件不阻塞后续会话（判断依据是句柄，不是文件存在）。
- `export` 只读项目，不拿这把锁，因此编辑器打开项目时也能导出；`install` 与 `play` 不接触项目目录。
- 锁只保证本机同一路径的互斥；NFS/SMB 等网络文件系统不做强保证。

## 8. 结果格式

成功（`ok: true`）：

```json
{
  "schema": "airoom.edit-plan/0.1",
  "ok": true,
  "dry_run": false,
  "applied": 2,
  "operations": [
    { "index": 0, "op": "add_zone", "ok": true },
    { "index": 1, "op": "add_object", "ok": true }
  ],
  "validation": {
    "room_problems": [],
    "room_warnings": [],
    "scene_issues": [],
    "has_errors": false,
    "has_warnings": false
  },
  "wrote": ["room.airoom.json", "scene.airoom.json"]
}
```

失败（`ok: false`）至少包含 `error` 与 `message`；如果失败发生在某个操作上，`operations` 里该操作带 `ok: false`、`reason`、`message`。

错误码总表：

| 错误码 | 含义 |
| --- | --- |
| `invalid_plan` | 计划为 null、缺少 `schema`、房间/场景输入为 null |
| `unsupported_schema` | `schema` 不是 `airoom.edit-plan/0.1` |
| `empty_plan` | `operations` 为空 |
| `unknown_op` | `op` 不在词汇表中 |
| `missing_field` | 缺少必需字段（消息带字段名） |
| `op_failed` | 某个操作被命令拒绝（详情看该操作的 `reason`） |
| `invalid_result` | 结果引入了新的校验错误且未允许 |
| `internal_error` | 执行器自身异常；CLI 不写文件 |
| `invalid_json` | 计划文件不是合法 JSON |
| `plan_missing` | 计划文件不存在/不可读 |
| `project_missing` | 项目目录不存在 |
| `project_locked` | 编辑器或另一个创作会话持有锁 |
| `manifest_invalid` | manifest 存在但无法解析 |
| `room_missing` / `room_invalid` | 房间文件缺失或无法解析 |
| `write_failed` | 落盘失败；房间文件已尽力恢复 |
| `usage` | 未知子命令/选项、缺少必需参数 |

### 8.1 export / install / play 结果

三个命令各有独立 schema，成功时都带 `ok: true`；失败时至少带 `error` 与 `message`。

`export` 成功：

```json
{
  "schema": "airoom.edit-export/0.1",
  "ok": true,
  "path": "C:\\out\\studio_01-1.0.0.airoom",
  "bytes": 123456,
  "id": "studio_01",
  "version": "1.0.0",
  "title": "示例房间",
  "warnings": [],
  "issues": []
}
```

`install` 成功：

```json
{
  "schema": "airoom.edit-install/0.1",
  "ok": true,
  "id": "studio_01",
  "version": "1.0.0",
  "title": "示例房间",
  "path": "C:\\Users\\<user>\\AppData\\Local\\AIRoom\\library\\studio_01\\1.0.0",
  "issues": []
}
```

`play` 成功（此处为 `--seconds` 到时结束）：

```json
{
  "schema": "airoom.edit-play/0.1",
  "ok": true,
  "ready": true,
  "surface": "window",
  "package": "C:\\Users\\<user>\\AppData\\Local\\AIRoom\\library\\studio_01\\1.0.0",
  "title": "示例房间",
  "host_url": "http://127.0.0.1:54321",
  "state_path": "C:\\Users\\<user>\\AppData\\Local\\AIRoom\\state\\studio_01.json",
  "logs": { "host": "...host.log", "player": "...player.log" },
  "seconds": 10,
  "stopped": "duration",
  "player_exit_code": null,
  "relaunches": 0,
  "warnings": []
}
```

- `stopped`：`duration`（`--seconds` 到时）、`signal`（Ctrl+C）或 `player_exit`（Player 正常退出）；会话失败时为 null。
- `relaunches`：壁纸面丢失后按退出码 3 重启 Player 的次数（最多 3 次）；重启后 `surface` 变为 `wallpaper`。
- `issues[]`：`{ code, path, message }`，`export` 保留设置/房间/场景/clip/打包各阶段的原因；`install` 保留包校验原因码。

附加错误码：

| 错误码 | 含义 |
| --- | --- |
| `manifest_missing` | 导出要求项目存在 `manifest.airoom.json` |
| `invalid_output` | `--out` 无法解析，或父目录无法创建 |
| `settings_invalid` | `settings.airoom.json` 有错误 |
| `room_invalid` / `scene_invalid` | 导出前的房间或场景校验失败 |
| `clip_preflight_failed` | 表演引用的 clip 无法解析 |
| `export_failed` | 打包、分发校验或写包失败 |
| `package_missing` | 要安装/播放的包文件或包目录不存在 |
| `package_invalid` | 包目录缺 manifest，或 `entry.room` 越界/缺失 |
| `package_unreadable` | 文件不是可读的 `.airoom` |
| `already_installed` | 同 id + 版本已在库中 |
| `not_installed` | 库中没有指定 id/版本 |
| `install_failed` | 安装或更新 `index.json` 失败 |
| `playback_unavailable` | 找不到 Host/Player 可执行文件，或不在 Windows |
| `host_failed` / `host_exited` | Host 未在 15 秒内报告监听地址 / 运行中退出 |
| `player_failed` / `player_exited` | Player 无法启动 / 非 0 退出 |
| `interrupted` | 等待 READY 期间被 Ctrl+C 中断 |
| `internal_error` | CLI 自身异常 |

`install` 还会透传 `package-format.md` §6 的包校验原因码（例如 `hash_mismatch`、`unsafe_path`、`redistribution_forbidden`），详情在 `issues[]`。`play` 的 `package_invalid` 也覆盖包 manifest 无法解析。

## 9. 安全与权限

- 创作接口是**显式授权**：调用者必须能运行本机命令并知道项目路径；没有常驻监听、没有远程入口、没有令牌。
- 计划文件被视为**不可信输入**：执行器只按词汇表读字段，任何 payload 都先经过命令的前置条件与 `RoomValidator` / `SceneValidator`；越界、重复、悬空引用都会被拒绝。
- 计划不能表达路径遍历、任意文件写入、进程启动或网络访问。
- CLI 不读取 `airoom.token`、不读取设置里的密钥、不调用模型、不访问网络。
- `export` / `install` / `play` 会在结果里返回项目外的绝对路径（包、库目录、状态与日志）——这是 Agent 继续操作所必需的；它们不包含令牌内容。`play` 会启动本机进程并把 Host/Player 输出写入日志文件。
- `export` 只读项目、不拿 `session.lock`，编辑器开着时也能导出；它读到的是各文件当前已落盘的内容。需要与编辑器内存状态一致时，先让编辑器保存。

## 10. 验收

- `--strict --filter E-AI-` 与 `--filter E-CLI-` 通过。
- `airoom-edit ops` 输出 40 个操作。用 `--op <操作名>` 查看嵌套字段的输入格式。
- 手动：对一个临时项目 `apply` 一个含 3 个操作的计划 → 文件变化、结果 `ok`；`--dry-run` 不改文件；在编辑器打开项目时 `apply` → `project_locked`；编辑器自己打开被锁项目 → 显示“项目已在另一处打开”。
- 手动：`export` → `install` → `play --seconds 10`，结果 `ready` 为 true、`stopped` 为 `duration`，退出码 0；全程不需要点 UI。
