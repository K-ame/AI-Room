# 设置模型规格（目标规范，规范性文档）

状态：**目标规范，随编辑器 UI 实施。** 本文定义通用、编辑器、运行时与作者声明四层设置；在实现落地前不改变现有 v0.1 契约。
相关：`editor-ui.md`、`operations.md` §1、`package-format.md`、ADR-0010、ADR-0013、ADR-0018。

> 实现说明（2026-11-09）：设置引擎已落在 `src/AIRoom.Settings`（net10.0，只依赖 BCL）：`AppSettingsStore` / `ProjectSettingsStore` 负责分层持久化与项目覆盖，`AuthorSettingsValidator` 负责作者声明校验（严格/宽松两种读取），`AuthorSettingsResolver` 负责覆盖 → 作者默认 → 绑定回退与依赖解析。Shell 已接入应用设置、项目覆盖、四层设置 UI、房间设置页与导入/导出校验；Unity 播放器暂停层的通用/运行时/房间三页设置已接入，运行时键与 8 个作者绑定在播放器中生效（见 §3.4、§6）；`observer.visible` 已校验、持久化并显示在房间设置页，但播放器当前没有观察者形象可渲染，暂不产生可见效果。

## 1. 原则

- **四层，不混用。** 通用设置对编辑器和播放器都生效；编辑器设置只影响编辑模式；运行时设置只影响播放；作者声明属于房间内容，只在播放时生效（包括编辑器的试玩）。
- **作者只能声明，不能执行。** 作者设置是纯数据，不允许脚本、表达式、插件、任意文件路径或网络地址。作者可添加功能开关与设置项，但只能绑定到白名单里的运行时行为。
- **一个设置一个稳定 id、一个类型、一个默认值、一个绑定。** UI 由声明生成，不手写每个控件；新增内置设置也必须进入本规格。
- **本地优先。** 设置只写本机数据目录；零遥测、无账号、默认不联网。
- **向前兼容但可诊断。** 未知字段读入时忽略；作者声明文件的未知绑定给出警告并隐藏该设置，不阻止房间播放。格式错误、类型错误和越界值阻止包通过校验。
- **改动可撤销。** 每个设置项、每个分组都能恢复默认；恢复默认只删除覆盖值，不删除作者默认。

## 2. 分层与作用域

| 层 | 作用域 | 存储 | 谁修改 | 典型内容 |
| --- | --- | --- | --- | --- |
| 通用 Common | 整个应用 | `{data}/settings.json` → `common` | 用户 | 语言、主题、界面缩放、减少动态效果、启动页 |
| 编辑器 Editor | 编辑模式 | `settings.json` → `editor`；项目覆盖在 `.airoom-editor/settings.json` | 用户、项目 | 网格、吸附、自动保存、撤销上限、视口速度 |
| 运行时 Runtime | 播放器 | `settings.json` → `runtime`；房间覆盖在 `rooms.<roomId>` | 用户 | 显示模式、画质、帧率、主音量、静音 |
| 作者声明 Author | 单个房间 | 包或项目根部的 `settings.airoom.json`；用户覆盖在 `rooms.<roomId>` | 作者声明，用户覆盖 | 功能开关、环境音音量、提示样式 |

- 通用设置是编辑器和运行时共同的基础层；它不是“编辑器设置”或“运行时设置”的副本。
- 作者声明的默认值不是用户设置；用户覆盖优先。作者不能读取或上传用户覆盖值。
- 作者设置只作用于运行时。编辑器的房间编辑行为（网格、吸附、命令）不受作者设置影响；试玩按运行时规则解析。

## 3. 文件与存储

### 3.1 应用设置 `settings.json`

位置见 `operations.md` §1 的数据目录。Schema：`airoom.app-settings/0.1`。

```json
{
  "schema": "airoom.app-settings/0.1",
  "common": {
    "language": "zh-CN",
    "theme": "dark",
    "ui_scale": 1.0,
    "reduce_motion": false,
    "start_page": "home"
  },
  "editor": {
    "grid_visible": true,
    "grid_snap": true,
    "grid_size": 0.25,
    "angle_snap_deg": 15,
    "scale_snap": 0.1,
    "autosave_minutes": 5,
    "undo_limit": 100,
    "viewport_camera_speed": 1.0,
    "show_stats": false,
    "show_gizmos": true,
    "import_scale": 1.0,
    "validate_on_save": true
  },
  "runtime": {
    "display_mode": "windowed",
    "quality": "high",
    "render_scale": 100,
    "msaa": 4,
    "post_aa": "smaa",
    "texture_quality": "full",
    "anisotropic_filtering": 4,
    "shadows": "medium",
    "vsync": true,
    "fps_cap": 60,
    "pause_on_focus_loss": true,
    "camera_navigation": false,
    "master_volume": 0.8,
    "muted": false,
    "show_fps": false
  },
  "rooms": {
    "studio-01": {
      "audio.ambient.volume": 0.6,
      "camera.auto_director": false
    }
  }
}
```

- **R-SET-1** 写设置必须原子（临时文件 + 替换），并保留一份最近可用的备份；不得因为设置文件损坏而阻止启动。
- **R-SET-2** 读取时忽略未知字段；写入时保留未知的顶层段与未知键，避免旧版本覆盖新版本写入的数据。无法保留时必须先备份原文件。
- **R-SET-3** 单个值无效（类型不符、越界、未知枚举）时回退到下一层默认值，记一次日志，不崩溃、不阻止启动。
- **R-SET-4** `rooms` 的键是房间 id：包使用 `manifest.id`，没有 manifest 的本地项目使用 `room.id`。一个房间的用户覆盖不写回包或项目；卸载包不删除覆盖（`operations.md` R-OPS-15），重新安装同 id 包时继续使用。
- **R-SET-5** `rooms` 只允许作者声明过的绑定 id。包更新后已不存在的绑定，其覆盖值在下次读取时忽略并记日志；不因此阻止播放。
- **R-SET-6** “删除本地数据”清除 `settings.json` 与房间覆盖；执行前二次确认。诊断包只带脱敏副本，不带 `rooms` 中的用户覆盖值。

### 3.2 项目编辑器设置 `.airoom-editor/settings.json`

Schema：`airoom.project-settings/0.1`。只包含 `editor` 段，作为应用 `editor` 设置的项目级覆盖。

```json
{
  "schema": "airoom.project-settings/0.1",
  "editor": {
    "grid_size": 0.5,
    "autosave_minutes": 10
  }
}
```

- 项目设置随项目文件夹走，但**不得**进入导出包（`.airoom-editor/` 已被排除）。
- 缺失、损坏或包含未知键时，按 `R-SET-2`/`R-SET-3` 处理；损坏文件先备份，再使用应用默认值。
- 项目设置只覆盖编辑器层，不得写入通用或运行时键；出现跨层键时忽略并记日志。

### 3.3 作者声明 `settings.airoom.json`

Schema：`airoom.settings/0.1`，权威定义见 `schemas/settings.schema.json`。文件位于包或项目根部，可选；缺失等价于“没有作者功能与设置”。

- 作者声明文件属于内容，随包导出；用户覆盖永远不写回它。
- 结构错误（JSON、schema、类型、默认值、范围、重复 id、依赖环、绑定类型不符）使包校验失败；未知绑定只给警告，设置隐藏。
- 文件不允许包含脚本、表达式、文件路径、URL 或任意 HTML。标签按纯文本显示。
- 包格式的说明见 `package-format.md` §2/§6；实现随编辑器 UI 加入；现有包校验不覆盖该文件。

### 3.4 播放器变更集 `state/runtime-pending.json`

播放器是独立进程，不直接改写 `settings.json`（原子写入与未知键保留由 Shell 独占，R-SET-1/R-SET-2）。播放器内修改的设置先写入数据目录的 `state/runtime-pending.json`（Schema：`airoom.pending-settings/0.1`），由 Shell 在播放结束或下次启动时合并：

```json
{
  "schema": "airoom.pending-settings/0.1",
  "room_id": "studio-01",
  "common": { "language": "ja", "reduce_motion": true },
  "runtime": {
    "display_mode": "borderless", "quality": "custom",
    "render_scale": 125, "msaa": 8, "post_aa": "smaa", "texture_quality": "full",
    "anisotropic_filtering": 16, "shadows": "high",
    "vsync": false,
    "fps_cap": 144, "pause_on_focus_loss": false, "camera_navigation": true,
    "master_volume": 0.35, "muted": false
  },
  "room": { "audio.ambient.enabled": true, "audio.ambient.volume": 0.4 }
}
```

- 各段可缺省。`runtime` 段一旦出现即整段视为用户当前值，合并后统一过 `RuntimeSettings.Normalize()`；越界值回退到内置默认（R-SET-3）。
- `common.language = "system"` 表示跟随系统语言，合并为 `null`；目录之外的语言忽略。
- `room` 以绑定 id 为键；空对象表示删除该房间的全部覆盖。缺 `room_id` 时忽略房间段。
- 合并成功后 Shell 删除变更集；文件缺失时无操作，schema 不符或无法解析时丢弃并记日志，不阻止启动。
- 变更集只位于本机数据目录，不进入包、项目或诊断包。

## 4. 通用设置

| 键 | 类型 | 默认 | 范围 / 取值 | 说明 |
| --- | --- | --- | --- | --- |
| `language` | choice | 系统语言 | `en` / `zh-CN` / `zh-TW` / `ja` / `ko` | 只影响应用 UI；作者文本原样显示（ADR-0010） |
| `theme` | choice | `dark` | `dark` / `light` / `system` | `system` 跟随操作系统；默认深色 |
| `ui_scale` | number | `1.0` | 0.75–2.0，步长 0.05 | 应用整体缩放；不改变 3D 视口分辨率 |
| `reduce_motion` | toggle | `false` | — | 关闭非必要动画、淡入淡出与自动镜头运动提示 |
| `start_page` | choice | `home` | `home` / `last_project` / `last_room` | 目标不存在时回退 `home`；早期版本默认且推荐 `home` |
| `advanced.log_level` | choice | `info` | `info` / `debug` | 只影响本机日志；不改变 Host 命令行参数 |

- 通用设置写入 `settings.json` 的 `common` 段；`advanced` 是 `common` 下的分组，不是独立层。
- 语言切换立即生效；数字、日期、百分比按当前区域格式化（ADR-0010）。

## 5. 编辑器设置

| 键 | 类型 | 默认 | 范围 | 说明 |
| --- | --- | --- | --- | --- |
| `grid_visible` | toggle | `true` | — | 视口网格 |
| `grid_snap` | toggle | `true` | — | 平移吸附 |
| `grid_size` | number | `0.25` | 0.05–5.0 m，步长 0.05 | 网格间距 |
| `angle_snap_deg` | number | `15` | 0–90°，步长 1；`0` 关闭 | 旋转吸附 |
| `scale_snap` | number | `0.1` | 0–1，步长 0.01；`0` 关闭 | 缩放吸附 |
| `autosave_minutes` | number | `5` | 0–60 分钟，步长 1；`0` 关闭 | 自动保存间隔 |
| `undo_limit` | number | `100` | 10–500，步长 10 | 撤销栈上限；超出时丢弃最旧记录 |
| `viewport_camera_speed` | number | `1.0` | 0.1–10，步长 0.1 | 视口导航速度倍率 |
| `show_stats` | toggle | `false` | — | 显示帧率、绘制调用与场景统计 |
| `show_gizmos` | toggle | `true` | — | 显示锚点、机位、灯光等辅助图标 |
| `import_scale` | number | `1.0` | 0.01–100，步长 0.01 | glTF/GLB 导入时的统一缩放 |
| `validate_on_save` | toggle | `true` | — | 保存前运行校验；关闭不改变导出前的强制校验 |

- 编辑器设置写入 `settings.json` 的 `editor` 段；项目覆盖写入 `.airoom-editor/settings.json` 的 `editor` 段。
- 编辑器设置页的改动写入项目覆盖；恢复默认删除项目覆盖中的对应值，应用级 `editor` 设置作为回退。
- 视口导航速度只影响编辑相机，不影响任何机位或运行时镜头。

## 6. 运行时设置

| 键 | 类型 | 默认 | 范围 / 取值 | 说明 |
| --- | --- | --- | --- | --- |
| `display_mode` | choice | `windowed` | `windowed` / `borderless` / `fullscreen` | 播放器窗口模式 |
| `quality` | choice | `high` | `low` / `medium` / `high` / `ultra` / `custom` | 画质档位；选择预设会填入 §6.1 的高级项，手动改动高级项后变为 `custom` |
| `render_scale` | choice | `100` | `50` / `75` / `100` / `125` / `150` / `200` | 内部渲染分辨率百分比；窗口与 UI 仍按原生像素输出 |
| `msaa` | choice | `4` | `0` / `2` / `4` / `8` | URP 管线 MSAA 采样数；`0` 关闭 |
| `post_aa` | choice | `smaa` | `off` / `fxaa` / `smaa` | 相机后处理抗锯齿；与 MSAA 独立叠加 |
| `texture_quality` | choice | `full` | `full` / `half` / `quarter` | 全局纹理 mip 限制：完整 / 半分辨率 / 四分之一 |
| `anisotropic_filtering` | choice | `4` | `1` / `2` / `4` / `8` / `16` | 各向异性过滤倍率；`1` 关闭 |
| `shadows` | choice | `medium` | `off` / `low` / `medium` / `high` | 主光阴影距离、贴图分辨率与级联数；`off` 同时关闭作者标注的投影灯 |
| `vsync` | toggle | `true` | — | 垂直同步 |
| `fps_cap` | choice | `60` | `30` / `60` / `90` / `120` / `144` / `0` | `0` 表示不限 |
| `pause_on_focus_loss` | toggle | `true` | — | 窗口失焦时暂停呈现与世界推进 |
| `camera_navigation` | toggle | `false` | — | 窗口面自由视角：鼠标拖拽环顾、`Ctrl`+拖拽环绕、中键平移、滚轮缩放、`WASD`/`QE` 移动、`R` 回到作者机位；关闭时镜头只跟随作者机位与自动导演 |
| `master_volume` | number | `0.8` | 0–1，步长 0.01 | 主音量；与作者环境音/音效倍率相乘 |
| `muted` | toggle | `false` | — | 全局静音；不改变音量值 |
| `show_fps` | toggle | `false` | — | 保留字段；当前播放器不绘制帧率叠加层，读取后忽略 |

- 运行时设置写入 `settings.json` 的 `runtime` 段。
- 播放器启动时接收 Shell 传入的运行时值并立即应用；暂停层设置页的改动实时生效，并通过变更集（§3.4）回写 `settings.json`。
- 窗口失焦暂停不弹暂停卡、不改变观察者在场；重新获得焦点后恢复并重新同步机位。该暂停只作用于 `window` 呈现面。
- `camera_navigation` 默认关闭，只作用于 `window` 呈现面；桌宠与壁纸面不接收导航输入。关闭开关会回到当前机位的作者构图；任何导航手势都会让自动导演暂停接管，直到下一次世界事件。
- `display_mode` 只作用于 `window` 呈现面；桌宠小窗与桌面壁纸是独立的呈现面，不通过 `display_mode` 选择（ADR-0021、`presentation-modes.md`）。`windowed` 使用上次的窗口尺寸（首次为 1280×720）；`borderless` 与 `fullscreen` 按显示器原生分辨率渲染，避免合成器把较小的缓冲放大导致整屏发虚。
- 全局主音量、静音与显示设置不进入房间包；作者不能覆盖。
- 画质档位只影响渲染与呈现，不改变 Core 世界状态、计划或事件。

### 6.1 画质预设与高级图形项

`quality` 的四个预设同时决定 Unity 品质等级与六项高级图形值：

| 预设 | Unity 等级 | `render_scale` | `msaa` | `post_aa` | `texture_quality` | `anisotropic_filtering` | `shadows` |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `low` | Low | 75 | 0 | `off` | `quarter` | 1 | `off` |
| `medium` | Medium | 100 | 2 | `fxaa` | `half` | 2 | `low` |
| `high`（默认） | High | 100 | 4 | `smaa` | `full` | 4 | `medium` |
| `ultra` | Ultra | 100 | 8 | `smaa` | `full` | 16 | `high` |

- 选择预设会覆盖 §6 表中的六项高级值；单独改动任一高级项会把 `quality` 置为 `custom`。`custom` 使用 Unity High 品质等级，其余项保持用户当前值。
- 读取设置文件或变更集时，如果 `quality` 是预设但高级值与上表不符，归一化为 `custom`，保证存储的档位名称与实际渲染一致；旧版播放器只写预设名时，按上表展开（§3.4）。
- 旧版本设置文件只有 `quality` 而没有高级键时，读取时按上表展开该预设，避免出现 `quality: low` 搭配高级默认值的错配。
- 所有项在播放器内即时生效，无需重启；Shell 设置页与暂停层设置页读取同一组值，经变更集（§3.4）回写。
- `render_scale` 只缩放内部渲染缓冲，窗口、鼠标坐标与暂停层 UI 仍按原生像素绘制，放大后不会整屏发虚。
- `msaa` 写入 URP 资产的采样数；`post_aa` 写入每台播放相机的 `UniversalAdditionalCameraData.antialiasing`（播放相机已开启后处理）。
- `texture_quality` 使用全局纹理 mip 限制（0/1/2 级）；`anisotropic_filtering` 同时设置全局各向异性上限与强制最小值，`1` 表示关闭。
- `shadows` 写入 URP 主光阴影：`low` 15 m / 1024 / 1 级联，`medium` 30 m / 2048 / 1，`high` 50 m / 4096 / 2；`off` 额外把作者标注的投影灯设为 `LightShadows.None`。附加光阴影由项目 URP 资产统一关闭，不随该选项变化。

## 7. 作者声明格式

### 7.1 文件示例

```json
{
  "schema": "airoom.settings/0.1",
  "features": [
    {
      "id": "auto_director",
      "label": "自动切镜",
      "description": "有镜头 cue 时自动切换到特写，结束后回到主镜头。",
      "default": true,
      "binding": "camera.auto_director",
      "group": "镜头",
      "order": 10
    },
    {
      "id": "ambient_audio",
      "label": "环境音",
      "default": true,
      "binding": "audio.ambient.enabled",
      "group": "声音",
      "order": 20
    },
    {
      "id": "hints",
      "label": "界面提示",
      "default": true,
      "binding": "ui.hints",
      "group": "界面",
      "order": 30
    }
  ],
  "settings": [
    {
      "id": "ambient_volume",
      "label": "环境音音量",
      "description": "在作者设定的音量上再乘一个倍率。",
      "type": "number",
      "default": 0.8,
      "min": 0,
      "max": 1,
      "step": 0.05,
      "unit": "×",
      "binding": "audio.ambient.volume",
      "requires": ["ambient_audio"],
      "group": "声音",
      "order": 10
    },
    {
      "id": "hint_style",
      "label": "提示样式",
      "type": "choice",
      "default": "minimal",
      "choices": [
        { "id": "minimal", "label": "简洁" },
        { "id": "detailed", "label": "详细" }
      ],
      "binding": "ui.hint_style",
      "requires": ["hints"],
      "group": "界面",
      "order": 20
    }
  ]
}
```

### 7.2 `features[]`

功能是作者声明的**布尔能力开关**，用户可以在房间设置里打开或关闭。

| 字段 | 必填 | 规则 |
| --- | --- | --- |
| `id` | 是 | 小写字母开头，只含 `a-z`、`0-9`、`_`、`-`，1–64 个字符；在 features + settings 中唯一 |
| `label` | 是 | 1–60 个字符，纯文本；按作者语言原样显示 |
| `description` | 否 | ≤ 200 个字符，纯文本 |
| `default` | 是 | 布尔；新用户首次播放时的值 |
| `binding` | 是 | 功能绑定，见 §7.4；类型必须是 toggle |
| `requires` | 否 | 最多 8 个其他功能 id；被依赖的功能关闭时本功能不可用；不允许环 |
| `group` | 否 | 1–40 个字符的纯文本分组名；缺省为“功能” |
| `order` | 否 | 0–9999 的整数；同组内升序，缺省 0 |

- 最多 64 个功能。
- 功能默认值不是安全边界；它只是 UI 初始值。用户覆盖优先。

### 7.3 `settings[]`

设置是作者声明的**值**，类型为开关、单选或数字。

| 字段 | 必填 | 规则 |
| --- | --- | --- |
| `id` | 是 | 规则同功能 id；在 features + settings 中唯一 |
| `label` | 是 | 1–60 个字符，纯文本 |
| `description` | 否 | ≤ 200 个字符，纯文本 |
| `type` | 是 | `toggle` / `choice` / `number` |
| `default` | 是 | 必须符合类型与取值范围 |
| `binding` | 是 | 设置绑定，见 §7.4；类型必须匹配 |
| `requires` | 否 | 最多 8 个功能 id；任一未启用时设置禁用并置灰 |
| `group` | 否 | 1–40 个字符的纯文本分组名；缺省为“设置” |
| `order` | 否 | 0–9999 的整数；同组内升序，缺省 0 |

按 `type` 追加：

| 类型 | 追加字段 | 规则 |
| --- | --- | --- |
| `toggle` | 无 | `default` 为布尔；绑定必须是 toggle |
| `choice` | `choices[]` | 2–16 项；每项 `{ id, label }`，id 为 `a-z0-9_-` 且唯一，label 1–40 字符；`default` 必须是其中一项的 id；id 必须属于绑定的允许集合 |
| `number` | `min`、`max`、`step`；可选 `unit` | `min < max`；`step > 0`；`default` 在 `[min, max]` 内；范围必须落在绑定允许范围内；`unit` ≤ 8 个字符 |

- 最多 128 个设置。
- `requires` 只引用 `features[]`，不引用其他设置；不允许环。
- 设置默认值必须是合法的绑定值；越界或类型不符是错误，不是警告。

### 7.4 绑定白名单

绑定是作者声明与运行时行为之间的唯一接缝。**白名单是封闭的**；新增绑定必须修改本规格与实现，不能由作者自定义。

| 绑定 | 类型 | 作者范围 | 缺省回退 | 说明 |
| --- | --- | --- | --- | --- |
| `camera.auto_director` | toggle | — | `true` | 允许 cue / 视线触发切镜；关闭时停在主镜头 |
| `camera.user_switch` | toggle | — | `true` | 允许用户在多机位房间手动切换；关闭时只能看导演选中的机位 |
| `audio.ambient.enabled` | toggle | — | `true` | 环境音总开关 |
| `audio.ambient.volume` | number | 0–1 | `1.0` | 环境音音量倍率；与每条环境音自身音量和主音量相乘 |
| `audio.effects.enabled` | toggle | — | `true` | 音效总开关 |
| `audio.effects.volume` | number | 0–1 | `1.0` | 音效音量倍率 |
| `ui.hints` | toggle | — | `true` | 显示操作提示与轻量 toast |
| `ui.hint_style` | choice | `minimal` / `detailed` | `minimal` | 提示样式；作者在 `choices` 中使用这两个 id |
| `observer.visible` | toggle | — | `true` | 显示观察者形象；不改变观察者在场与 Agent 事件 |

- 绑定类型必须与设置/功能类型一致，否则是错误 `settings_binding_type_mismatch`。
- 数字设置的作者 `min`/`max` 必须是绑定范围的子区间；用户覆盖值同时受作者范围与绑定范围约束，越界时夹到边界并记日志。
- 音量的最终值是 `master_volume × 条目自身 volume × 绑定倍率`；任一层静音都得到静音。
- 未知绑定是警告 `settings_binding_unknown`：该功能/设置不显示，其余设置照常工作，包仍可播放。
- 同一绑定在一个文件中只能被声明一次；重复是错误 `settings_binding_duplicate`。

### 7.5 校验

作者声明文件的校验返回错误与警告两类。错误使包/项目不能导出，也阻止安装；警告不阻止播放，但在库详情与编辑器中显示。

| 代码 | 级别 | 条件 |
| --- | --- | --- |
| `settings_invalid` | 错误 | 文件不是合法 JSON、schema 不受支持、根不是对象 |
| `settings_id_invalid` | 错误 | id 不符合规则，或 features/settings 重复 |
| `settings_label_invalid` | 错误 | label/description/group/unit 超长或为空 |
| `settings_type_invalid` | 错误 | `type` 不是三种之一，或类型专属字段缺失/多余 |
| `settings_default_invalid` | 错误 | 默认值类型不符、choice 不在 choices 中、数字越界 |
| `settings_range_invalid` | 错误 | `min >= max`、`step <= 0`，或范围超出绑定允许范围 |
| `settings_choice_invalid` | 错误 | choices 少于 2 项、多于 16 项、id 重复或不在绑定允许集合 |
| `settings_requirement_unknown` | 错误 | `requires` 引用了不存在的功能 |
| `settings_requirement_cycle` | 错误 | 功能依赖成环 |
| `settings_too_many` | 错误 | 功能超过 64 或设置超过 128 |
| `settings_binding_unknown` | 警告 | 绑定不在白名单；该设置隐藏 |
| `settings_binding_type_mismatch` | 错误 | 绑定类型与声明类型不符 |
| `settings_binding_duplicate` | 错误 | 同一绑定被声明多次 |

- 未知字段：schema 校验拒绝（与 `room.schema.json` 一致），便于作者发现拼写错误；运行时读取时忽略未知字段以向前兼容。
- 校验顺序不影响结果集合；所有问题一次返回，按 `code`、`path`、`message` 排序（与包校验一致）。
- 运行时遇到损坏的作者声明文件：不崩溃，隐藏作者设置，使用回退值，并在日志中记录一次。

### 7.6 UI 映射

- **功能在前，设置在后。** 房间设置页先显示 `features[]`，再按 `group` 分组显示 `settings[]`；组内按 `order` 升序，同序按 label 的当前显示顺序稳定排序。
- **控件：** toggle 用开关；choice 用下拉或分段控件（选项 ≤ 4 时可用分段）；number 用滑块 + 数字输入（`step` 决定步进），带 `unit` 时显示单位。
- **依赖：** `requires` 未满足时置灰并显示原因；不隐藏依赖链，避免用户困惑。
- **修改标记：** 与作者默认值不同的项显示小圆点；分组标题显示“已修改 N 项”。
- **恢复：** 每项、每组、整个房间设置都可恢复默认；恢复只删除用户覆盖。
- **搜索：** 设置页支持按 label 搜索；作者文本按原样匹配，不做机器翻译。
- **来源标记：** 作者设置区域带“由作者提供”标识；全局设置不显示该标识。
- **安全渲染：** label/description/unit 按纯文本渲染，转义 HTML；不解析 Markdown、富文本或链接。

### 7.7 优先级

| 场景 | 解析顺序（从高到低） |
| --- | --- |
| 通用设置 | 用户值 → 内置默认 |
| 运行时设置 | 用户值 → 内置默认 |
| 编辑器设置 | 项目 `.airoom-editor/settings.json` → 应用 `editor` → 内置默认 |
| 作者设置 | 房间用户覆盖 `rooms.<roomId>.<binding>` → 作者 `default` → 绑定缺省回退 |

- 作者绑定不与运行时全局键重名；如果未来新增重名绑定，必须先修改本表并说明优先级。
- 恢复某一项默认 = 删除对应层级的覆盖值，然后重新按上表解析。
- 包升级后：仍存在的绑定保留用户覆盖；已删除的绑定丢弃覆盖并记日志；新增设置使用作者默认值。

### 7.8 示例：应用设置与项目覆盖

见 §3.1 与 §3.2。关键点：

- `settings.json` 的 `rooms` 只存作者绑定，不存 `master_volume`、`quality` 等全局键。
- 项目 `.airoom-editor/settings.json` 只存 `editor` 段，不存通用或运行时键。
- 导出包不包含 `.airoom-editor/`，也不包含任何用户覆盖。

### 7.9 安全与隐私

- 作者设置是**纯数据**：不执行脚本、不加载插件、不解析表达式、不访问文件系统或网络。
- 绑定白名单防止作者通过设置名触发任意代码或任意反射。
- 文本按纯文本渲染；不允许 HTML、Markdown 链接、外部图片。
- 设置只保存在本机；诊断包包含脱敏的 `settings.json`，不包含房间用户覆盖。
- 设置文件损坏、权限不足、磁盘满都不得阻止启动；写入失败时保留旧文件并提示。

### 7.10 明确非目标

- 作者自定义脚本、插件、表达式或任意绑定。
- 每个物件/锚点的独立设置项。
- 键位重绑定编辑器（后续版本再定）。
- 主题编辑器、在线配置、云同步、账号绑定。
- 机器翻译作者文本。
- 让作者覆盖全局画质、帧率、主音量或隐私设置。

### 7.11 验收

实现已完成；以下测试在 `tests/AIRoom.Tests/SettingsTests.cs`：

| 编号 | 场景 |
| --- | --- |
| ST-01 | 通用/运行时/编辑器三层解析顺序；项目覆盖优先于应用编辑器设置 |
| ST-02 | 作者默认、用户房间覆盖、绑定回退的优先级 |
| ST-03 | toggle/choice/number 的默认值、范围、choices 校验 |
| ST-04 | `requires` 依赖、缺失功能、依赖环 |
| ST-05 | 未知绑定只警告且隐藏；类型不符是错误 |
| ST-06 | 导出包不包含 `.airoom-editor/` 与用户覆盖 |
| ST-07 | 设置文件损坏、未知字段、越界值的回退与备份 |
| ST-08 | 作者文件不能引入脚本/路径/URL；标签按纯文本渲染 |
| ST-09 | 播放器变更集的合并、`system` 语言、空房间覆盖与非法值回退 |
| ST-10 | 画质预设展开高级项、手动改动画质变 `custom`、越界值归一化、`settings.json` 与变更集往返 |
