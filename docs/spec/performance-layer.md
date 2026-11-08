# 角色表演与镜头导演规格（v0.2 目标，规范性文档）

依据：ADR-0016。实现：数据校验在 `AIRoom.Editing`；引擎无关的表演选择、cue 匹配与镜头导演在 `AIRoom.Presentation`（纯逻辑可单测）；Unity 层只负责把选择结果与机位应用到画面。
本文只定义**数据形状与规则**；具体动画 clip 由作者提供，不内置任何素材。

## 1. 范围

- 表演层把 Core 的逻辑段映射为身体动画、道具动画、表情、可选音效与镜头切换。
- **不改变逻辑状态**：表演层不得修改位置、活动、剩余时间、物件状态或 `Gaze`。
- 没有绑定表演的段仍然合法：播放端回退到该 verb 的默认动画；没有默认动画时保持稳态姿势。
- **首要消费者是编辑器**：作者要能在编辑器里导入 clip、绑定表演、排微动作、摆机位、编排切镜并预览；播放端只消费导出后的数据。数据形状必须为此服务，不能只满足播放。
- 非目标：程序化 IK、寻路表演、物理、随机 idle、动态运镜、内置音效、TTS、口型合成。

## 2. 数据形状

### 2.1 表演（`performances[]`，位于房间文档）

```json
{
  "id": "desk_draw_loop",
  "match": { "verb": "draw", "object": "desk_pc" },
  "body": { "clip": "anim/desk_draw", "loop": true },
  "props": [
    { "object": "desk_chair", "clip": "anim/chair_idle_spin", "start": 0.0, "end": 0.4 }
  ],
  "micro": [
    { "clip": "anim/micro_lean_back", "at": "early" },
    { "clip": "anim/micro_shift_weight", "at": "mid" },
    { "clip": "anim/micro_stretch", "at": "late" }
  ],
  "sounds": [
    { "on": "start", "clip": "sfx/chair_creak", "volume": 0.6, "loop": false, "spatial": true }
  ]
}
```

- `id` 在房间内唯一。
- `match.verb` 必填；`match.object` 与 `match.anchor` 可选，用于同一 verb 在不同物件上的不同表演。匹配时越具体越优先：`verb+object+anchor` > `verb+object` > `verb+anchor` > `verb`；同优先级按声明顺序取第一条。
- `body.clip` 必填。`loop` 默认 `false`。段被中断时，表演在下一个稳态结束，不播完剩余部分。
- `props[]` 是可选的成对道具动画。`start` / `end` 是**归一化段进度**，范围 `[0, 1]`，`start < end`；缺省表示覆盖整段。道具动画必须与身体 clip 同时开始/结束，保持重量感。
- `micro[]` 见 §3。
- `sounds[]` 见 §6。

### 2.2 机位角色（`cameras[]`）

机位沿用 ADR-0009 的字段，新增两个可选字段：

```json
{ "id": "cam_face", "role": "closeup", "pos": [1.2, 1.35, -0.4], "look_at": [0.6, 1.3, 0.4], "fov_deg": 35 }
```

- `role`：`wide`、`medium`、`closeup`、`insert`，缺省 `wide`。
- `primary`：最多一台；`primary` 的 `role` 必须是 `wide` 或 `medium`。
- 机位不能有动画；`pos` / `look_at` 在播放态保持固定。

### 2.3 镜头 cue（`cues[]`，位于房间文档）

```json
{
  "id": "cut_face_on_look_screen",
  "on": "gaze_changed",
  "gaze": "desk_pc",
  "camera": "cam_face",
  "priority": 10,
  "hold_s": 3
}
```

- `on`：`segment_started`、`segment_finished`、`gaze_changed`、`state_changed`。
- 触发条件字段：`segment`（形如 `use:draw`、`emote:laugh`）、`gaze`（物件 id、`observer`、`camera`、`away`）、`state`（`objectId:key=value`）。
- `camera` 必填，必须是存在的机位。
- `priority`：整数，缺省 0。多个 cue 同时命中时取最高者；相同优先级按声明顺序。**优先级低于 20 的 cue 不得在 `travel` 段触发。**
- `hold_s`：该镜头的最长停留秒数；缺省按角色默认值（§4.3）。
- `min_dwell_s`：可选，覆盖默认最短停留。

## 3. 微动作与确定性

- 微动作只在**可打断段**（`use`、`idle`）上触发；`travel`、`approach_hold`、`emote`、`say` 不触发。
- `at` 取 `early`、`mid`、`late`，分别对应段进度的 `[0, 0.34)`、`[0.34, 0.67)`、`[0.67, 1]`。
- 同一相位可以有多条微动作；播放端必须用**确定性函数**选择，输入为段开始时刻（模拟时间）与表演 `id`，相同输入必须得到相同结果。
- **禁止随机数**；不得用启动时刻、帧率、真实时钟或对象哈希作为种子。
- 微动作不改变 Core 状态；它只驱动身体表现层。微动作不得进入下一段，也不得延迟段结束。
- 物件状态变化（例如杯子从满到空）可以改变可用的 micro 集合；选择规则仍必须确定。

## 4. 镜头导演

### 4.1 默认机位

- 每个房间必须有一台 `primary` 机位；没有标记时取 `cameras[0]`。
- 播放默认停在 `primary`。没有 cue、没有视线触发时，导演不得自行切镜。

### 4.2 切换条件

导演只响应三类输入：

1. `IWorldListener` 的 `OnSegmentStarted` / `OnSegmentFinished` / `OnGazeChanged` / `OnObjectStateChanged` 匹配到 `cues[]`。
2. `Gaze` 指向的物件或观察者存在对应的 `gaze_changed` cue。
3. 当前临时镜头达到 `hold_s` 或被新的更高优先级 cue 取代。

### 4.3 停留与回到主镜头

- 任何镜头最短停留 `0.5 s`；`wide` 最短停留 `2 s`。
- `closeup` 最长 `6 s`，`insert` 最长 `2 s`；到时必须回到主镜头或由更高优先级 cue 接管。
- 视线离开触发目标时，由该视线进入的镜头立即结束（不受最短停留限制，但不得短于 `0.5 s`）。
- 段结束时，若不是主镜头且没有新 cue，回到主镜头。
- 回到主镜头是硬切，不做过渡动画。

**实现状态（播放端，2026-11-08）**

- Unity 播放器是独立进程，拿不到 Core 的 `IWorldListener`；它以约 250 ms 的间隔轮询 `GET /state`，由 `AIRoom.Presentation.SnapshotEventFeed` 比较相邻快照，生成段开始/结束、视线变化与物件状态变化，再驱动同一个 `CameraDirector`。`GET /events` 只承载信息性事件，不用于切镜。
- 播放器看到的第一个快照只建立基线：从段中间打开时不补播此前的 `segment_started`。两个快照之间开始并结束的段无法被观察到，这是轮询接缝的已知限制；事件时间取观察时刻。
- 默认机位是 `primary`（没有标记时 `cameras[0]`）。手动切机位（`1..9`、`[` / `]`、`C`）在下一次世界事件前优先；事件到达后自动导演重新接管。

### 4.4 禁止项

- 不得在播放态移动、旋转、缩放或改变机位 `fov_deg`。
- 不得跟随角色、环绕、手持抖动或自动构图。
- 不得为每台机位复制场景或动画状态（ADR-0009、ADR-0014）。
- 多路同时显示（监控墙）时，导演规则只作用于“主动播放视图”；其他视图固定使用各自的机位。

## 5. 视线

- `Gaze` 来自 Core 的 `look` / `approach_camera` 段，表演层只读。
- 角色默认看向当前活动物件；没有活动时看向 `+Z`（ADR-0009）。
- 除 `look(observer|camera)` 与 `approach_camera` 外，表演、微动作与待机动画**不得**让角色看向镜头或观察者。
- `look(away)` 不触发切镜，除非存在显式的 `gaze_changed` cue。

## 6. 可选音效

- `sounds[]` 是可选能力；没有该字段时完全静音，不影响任何逻辑。
- `on`：`start`、`end`、`micro:<id>`、`state:<objectId>`、`gaze`。
- `clip` 必须引用包内音频资产；支持 `.ogg` 与 `.wav`（ADR-0011）。
- `volume` 取 `[0, 1]`，缺省 `1`；`loop` 缺省 `false`；`spatial` 缺省 `true`。
- 播放受可见性约束（ADR-0014）：不可见时可以不播，重新进入视野时按当前状态恢复，不补播。
- 声音不得阻塞 tick、段推进或镜头切换；队列满时丢弃最旧的非循环 cue。
- 不内置任何音效库；不做语音合成；不做行为触发的 TTS。

**实现状态（播放端，2026-11-08）**

- `RuntimeAudioDirector` 复用快照差异驱动 `start`/`end`/`gaze`/`state:<objectId>`/`micro:<clip>` 五类触发；表演按 `PerformanceSelector` 的 verb/object/anchor 特异性选择。`micro` 在进入 early/mid/late 相位时按 `SelectMicro` 的确定性结果触发一次，相位跳变不补播。
- 第一个快照只建立基线，段开始前不补播；被中断的段不播 `end`。当前只做 2D，`spatial` 被解析但忽略；声音播放不阻塞 tick、段推进或切镜。解码与失败处理见 `audio.md` §3.1。

## 7. 可见性与恢复

- 表演层遵循 ADR-0014：角色或道具不在任何已显示机位视野内时，可以停止骨骼、表情、特效与高频更新。
- 重新进入视野时，按当前逻辑状态恢复到**稳态**：循环 clip 从中段继续，或直接落到循环起点；不补播离开期间的动画。
- 微动作按逻辑时间重新计算选择结果，不保留“离开时的进度”。
- 导演在恢复时重置为主镜头，除非恢复瞬间就有匹配的视线 cue。

## 8. 编辑器职责

这一层是编辑器功能，不是运行时特效。作者必须能在不写 JSON 的情况下完成以下工作：

### 8.1 资产与 clip 库

- 导入 glTF / GLB 动画、VRM 表情与音频；自动生成 clip id，允许重命名。
- clip 库可按资产、对象、verb 过滤；每个 clip 可循环预览、显示时长与骨骼范围。
- 导入失败必须给出具体节点/轨道，不得静默跳过。

### 8.2 绑定表演

- 选择“物件 + verb（+ 可选锚点）”作为匹配条件，指定身体 clip。
- 同一 verb 可在不同物件上有不同表演；编辑器显示当前匹配的优先级与实际命中的条目。
- 未绑定表演的 verb 在列表中标出，导出前给出提示，但不阻止导出。

### 8.3 微动作与道具

- 在段的时间轴上添加微动作，指定 `early` / `mid` / `late`；同一相位可放多条。
- 道具动画以独立轨道显示，可拖拽 `start` / `end`；编辑器实时对齐身体与道具。
- 预览必须使用与播放端相同的确定性选择规则，作者看到的就是播放时的结果。

**实现状态（编辑器轨道）**

- `PerformanceTimeline`（`AIRoom.Presentation`）是轨道的只读模型：身体 clip、道具区间与微动作相位带。缺失的道具区间按 `start=0` / `end=1` 显示；空条目跳过，但保留其余条目的原声明序号。
- 相位带固定为 `early [0, 0.34)`、`mid [0.34, 0.67)`、`late [0.67, 1]`，边界取自 `MicroActionPhases.EarlyEnd` / `MidEnd`，与 `PerformanceSelector.PhaseAt` 共用；编辑器和播放端不得各写一套阈值。
- 身体轨道占满整段；每个道具一条独立轨道，色条两端为拖动手柄，拖动更新 `start` / `end`（步进 0.01，最短区间 0.01）。松开时以一条 `SetPerformance` 提交，一次拖动对应一步撤销。
- 微动作以相位带中心的彩色标记显示（早/中/晚分别用强调/警告/成功色）；未知相位标红并显示为未知，不静默丢弃；同一相位的多条按声明顺序全部显示。
- 越界的作者值照原样显示并交给 R-PF-3 报错；编辑器只在绘制和拖动时把进度夹取到 `[0, 1]`。
- 运行时微动作/道具播放接入后，预览必须直接调用 `PerformanceSelector` 的同一套选择逻辑，不得在 Shell 复制规则。

### 8.4 机位与切镜

- 在场景中放置机位手柄，指定 `role`、`primary`、`fov_deg`；俯视图显示覆盖范围。
- cue 编辑器用选择器指定触发条件（段、视线、状态），不要求作者手写字符串。
- 时间轴显示每次切镜，标出最短停留、最长时长与被覆盖的低优先级 cue。
- 可逐台预览，也可按 cue 顺序播放一段，检查节奏。

### 8.5 音效（可选）

- 在表演上添加声音 cue，选择触发点、音频与音量；默认关闭。
- 没有音频资产的项目不显示该面板，不影响其他编辑。

### 8.6 预览、校验与撤销

- 预览使用真实的 `AIRoom.Presentation` 导演与选择器，不复制一套规则。
- 校验面板列出 R-PF-1~10 的错误与警告；错误阻止导出，警告需确认。
- 导出前额外对表演引用的 clip 做预检（`ClipPreflight`）：id 必须唯一解析到库条目，条目必须带有资产与 animation 名称，资产必须仍在项目内，且当前扫描仍包含该 animation；任何一项不满足都阻止导出并逐条列出。资产存在但无法读取只警告放行，运行时仍按 ADR-0024 回退到程序化姿势。
- 所有修改走 `IEditCommand` 与文档对象；预览不得改写房间数据。
- 撤销/重做必须覆盖表演、cue、机位与道具轨道，精确还原声明顺序。

## 9. 校验规则

| 编号 | 规则 |
| --- | --- |
| R-PF-1 | `performances[].id` 唯一；`match.verb` 非空；`match.object` / `match.anchor` 存在 |
| R-PF-2 | `body.clip` 在包内存在；`props[].object` 存在且 `props[].clip` 存在 |
| R-PF-3 | `props[].start` / `end` 在 `[0, 1]` 且 `start < end` |
| R-PF-4 | `micro[].at` 只能是 `early` / `mid` / `late` |
| R-PF-5 | `cues[].camera` 存在；`on` 合法；触发条件字段存在 |
| R-PF-6 | 最多一台 `primary`；`primary.role` 只能是 `wide` / `medium` |
| R-PF-7 | `sounds[].clip` 在包内存在；`volume` 在 `[0, 1]` |
| R-PF-8 | 没有 cue 触达的 `closeup` / `insert` 记为**警告**，不是错误 |
| R-PF-9 | 表演、微动作与声音不得引用 `observer`，除非匹配 verb 为 `look` / `approach_camera` |
| R-PF-10 | 表演数据不得包含可执行内容；只允许本规格列出的字段 |

校验错误使用 `RoomValidator` 的既有格式；警告单独返回，不阻止保存，但导出前必须由作者确认。
