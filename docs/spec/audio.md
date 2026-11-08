# 音频规格（v0.2 目标，规范性文档）

状态：**数据、编辑层、播放端与编辑器界面已实施（2026-11-08）**：`audio` schema、`RoomDefinition` DTO、`RoomValidator`、`AddAudio/UpdateAudio/RemoveAudio`、`PackageValidator`、Unity 播放端，以及编辑器的“音频”面板（导入、绑定、试听）已落地。v0.1 的房间没有 `audio` 字段，行为不变。
音频只属于播放端表现；Core 与 Headless Host 不读取、不解码、不播放音频。

## 1. 范围

- 支持：环境音（循环、音量、淡入淡出）、对象/行为音效（一次性）、全局音量与静音。
- 不支持：语音合成、语音与 `say` 的自动绑定、3D 衰减/遮挡/混响（当前只做 2D）、在线素材、DRM 音频。
- 应用不附带任何音频素材；空声明或没有 `audio` 字段的房间必须合法且静音可用。

## 2. 房间声明

在 `room.airoom.json` 根增加可选对象：

```json
"audio": {
  "ambient": [
    { "id": "rain", "file": "assets/audio/rain.ogg", "volume": 0.4, "loop": true, "fade_ms": 800 }
  ],
  "effects": [
    { "id": "typing", "file": "assets/audio/typing.wav", "volume": 0.7,
      "on": { "object": "desk_pc", "verb": "use" }, "when": "start" }
  ]
}
```

| 字段 | 规则 |
| --- | --- |
| `ambient[].id` | 必填，房间内唯一；1–64 个字符 |
| `ambient[].file` | 必填，包内相对路径，必须以 `assets/audio/` 开头 |
| `ambient[].volume` | 0–1，默认 0.5 |
| `ambient[].loop` | 默认 true；false 时播完停止 |
| `ambient[].fade_ms` | 0–10000，默认 500；进入与离开时的淡入淡出时长 |
| `effects[].id` | 必填，房间内唯一 |
| `effects[].file` | 必填，规则同 `ambient.file` |
| `effects[].volume` | 0–1，默认 0.7 |
| `effects[].on.object` | 必填，必须存在同名 object |
| `effects[].on.verb` | 必填，该 object 必须有此 verb 的 affordance |
| `effects[].when` | `start` 或 `finish`，默认 `start`；对应当前段的开始/结束 |

限制：`ambient` 最多 8 条，`effects` 最多 128 条；同一 `(object, verb, when)` 最多一条 effect，重复即校验失败。`audio` 内不允许未知字段。
触发以段的实际行为为准：`use`/`idle` 的隐式 `travel` 段不触发；被中断的段不触发 `finish` 音效。

## 3. 规则

| 编号 | 规则 |
| --- | --- |
| R-AUD-1 | `audio` 缺失或为空对象等价于没有音频，房间合法 |
| R-AUD-2 | 被引用的文件必须在包的文件清单里存在，且扩展名为 `.ogg` 或 `.wav`（不区分大小写）；否则房间校验失败 |
| R-AUD-3 | 单文件 ≤ 20 MiB；单包音频总量 ≤ 256 MiB；采样率必须是 44.1 kHz 或 48 kHz；Ogg 必须是 Vorbis，WAV 必须是未压缩 PCM |
| R-AUD-4 | Core 只保存声明；`World`、快照、`Observe` 结果中不出现音频数据或播放状态 |
| R-AUD-5 | 多台机位共享同一份场景与同一环境音（ADR-0009）；新增、删除或切换机位不得重启或叠加环境音 |
| R-AUD-6 | 文件缺失或解码失败：跳过该条，记录一次日志，世界状态不变，不得崩溃 |
| R-AUD-7 | 全局静音与音量跨会话保存；系统静音、设备不存在、设备被拔出都不得报错或阻塞 |
| R-AUD-8 | 不联网获取音频，不做 TTS，不自动把 `say` 文本转成声音 |
| R-AUD-9 | 环境音在进入房间时按 `fade_ms` 淡入；离开房间或关闭渲染时淡出并暂停，不持续占用解码线程 |
| R-AUD-10 | 音频文件的授权由作者在 `CREDITS.md`/许可证中声明；应用只展示，不代为判定 |

### 3.1 实现状态（播放端，2026-11-08）

- 播放器以约 250 ms 的 `GET /state` 轮询为事件源。`AIRoom.Presentation.RuntimeAudioDirector` 用与镜头导演相同的快照差异决定何时触发环境音、房间音效与表演 `sounds[]`；Unity 只负责解码、淡入淡出与混音（`PlaybackAudio`）。
- 首个快照只建立基线，从段中间打开时不补播 `start` 音效。段在 `End` 之前被替换视为中断，不播 `finish`/`end`；观察时刻与 `End` 相差 250 ms 以内算正常结束。
- 环境音在加载时各建一个 `AudioSource`，音量从 0 按 `fade_ms` 淡入；暂停时淡出并暂停，继续时淡入。暂停期间到达的 cue 直接丢弃，不排队补播。
- 声明过的音频文件在启动时全部预解码一次（同一路径只解码一次），失败按 R-AUD-6 记录一次并跳过；解码前先用 `AudioFileProbe` 检查容器与采样率。单包上限 256 MiB，内存占用随声明文件大小增长。
- 当前只做 2D：`spatial` 字段被解析但不生效，`AudioSource.spatialBlend` 恒为 0。循环 cue 播到下一个段边界停止；循环环境音不受影响。
- 全局音量与静音当前存在播放器 `PlayerPrefs`（`airoom.audio.*`），`M` 静音、`-`/`=` 调整；Shell 的 `RuntimeSettings.MasterVolume/Muted` 尚未下发到播放器。设备缺失或系统静音由 Unity 自行处理，不报错。

## 4. 编辑

- 导入：编辑器的“音频”底栏面板提供“导入音频”，把文件复制到项目的 `assets/audio/`；重名沿用资产导入的冲突流程（保留两者/替换/跳过）。导入是文件操作，撤销只移除声明、不删除已导入的文件（同一文件可能被多条声明引用；与 glTF 导入一致）。
- 绑定：面板按环境音与音效分组列出声明，新增与修改分别创建 `AddAudio` 与 `UpdateAudio`，删除用 `RemoveAudio`；物件与 verb 下拉来自当前房间数据，`assets/audio/` 之外的路径不会出现在文件下拉里。命令前置条件不满足时在修改任何数据前抛 `EditException`，界面显示拒绝原因。
- 试听：面板中每条声明都可试听，编辑模式的预览与房间世界状态无关，不推进时间、不产生事件。试听由 WPF `MediaPlayer` 完成：WAV 直接可用，Ogg 需要系统安装 Vorbis 解码器；解码失败时提示原因而不是静默。
- 文件重命名或删除导致引用悬空时，编辑命令拒绝执行并给出可读原因；面板保留原路径以便作者修正。

## 5. 校验分层

| 层 | 检查 |
| --- | --- |
| `RoomValidator`（Core） | id 唯一、数值范围、`on.object`/`on.verb` 存在、条数上限、字段集合 |
| `PackageValidator` | `files` 清单、扩展名、大小、总音频预算 |
| 播放器 | 解码、采样率、设备；失败按 R-AUD-6 处理 |

## 6. 测试

- `P-15`：`audio` 文件类型、大小与引用规则；空音频合法。
- `E-AUD-01~04`：导入、绑定、撤销、悬空引用。
- `C-10`：`room.schema.json` 的 `cameras`/`facing`/`audio` 键集合与 DTO 一致。
- 播放端测试在 Unity 层进行；Host 启动含音频声明的房间必须成功且不加载音频。
- 编辑器面板为手动验收：导入 `.ogg`/`.wav` → 添加环境音与音效 → 应用 → 撤销/重做 → 逐条试听；WPF 层不在契约测试内。
