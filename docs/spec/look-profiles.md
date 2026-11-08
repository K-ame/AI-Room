# Look 参数规格（v0.1 目标，规范性文档）

依据：ADR-0014。实现：`unity/AIRoom.Unity/Assets/AIRoom.Unity.Runtime/Runtime/LookProfile.cs`、`ToonLookApplier.cs`、`Shaders/AIRoomToon.shader`；内置预设位于 `Assets/AIRoom.Unity.Runtime/Resources/Looks/`。

Look 是展示房间与 `ToonShowcase` 的灯光/后处理配方，不是播放端对全部材质的全局覆盖。播放时角色按 VRM 自带的 MToon 参数渲染、房间按 glTF PBR 渲染，Look 不参与（ADR-0026）。同一份展示场景换一组 Look 参数，就得到另一套三渲二气质；作者不需要改材质或写 shader。

## 1. 文件与加载

- 一个 Look 是一个 UTF-8 JSON 文件，扩展名 `.json`，字段名见 §2。
- 预设按文件名 stem 作为 id：`warm_studio`、`night_window`、`morning_soft`。
- 运行时从 `Resources/Looks/<id>` 读取；编辑模式把 Look 作为项目资产保存，导出时随包写入。
- Look 只影响渲染，不进入 `AIRoom.Core` 的世界状态，不改变逻辑、行为、碰撞或锚点。
- 未知字段忽略；缺失字段使用 `LookProfile` 的默认值。颜色只接受 `#RRGGBB` 或 `#RRGGBBAA`。

## 2. 字段

| 字段 | 类型 | 范围 | 默认 | 含义 |
| --- | --- | --- | --- | --- |
| `name` | string | 非空 | `Warm Studio` | UI 显示名 |
| `shadowColor` | color | — | `#6B5A78` | 暗部染色，乘在材质基色上 |
| `shadowThreshold` | float | `[0, 1]` | `0.42` | 明暗分界；越大暗部越多 |
| `shadowSoftness` | float | `[0.001, 0.5]` | `0.06` | 分界过渡宽度；越小越硬 |
| `rimColor` | color | — | `#FFE0B8` | 边缘光颜色 |
| `rimPower` | float | `[0.5, 16]` | `5` | 边缘光收窄程度 |
| `rimIntensity` | float | `[0, 4]` | `0.55` | 边缘光强度 |
| `specColor` | color | — | `#FFFFFF` | 高光颜色 |
| `specIntensity` | float | `[0, 4]` | `0.2` | 高光强度 |
| `specThreshold` | float | `[0, 1]` | `0.55` | 高光分界 |
| `specSoftness` | float | `[0.001, 0.2]` | `0.05` | 高光过渡宽度 |
| `specPower` | float | `[1, 256]` | `24` | 高光收窄指数；越大高光越小 |
| `outlineColor` | color | — | `#221A2B` | 描边颜色 |
| `outlineWidth` | float | `[0, 0.05]` | `0.01` | 世界空间外扩宽度，米；0 关闭 |
| `ambientColor` | color | — | `#FFFFFF` | 环境补光颜色 |
| `ambientIntensity` | float | `[0, 4]` | `0.35` | 环境补光强度 |

## 3. 着色语义

- **漫反射**：`ndl = saturate(dot(N, L))`，`ramp = smoothstep(threshold - softness, threshold + softness, ndl)`，颜色在 `albedo * shadowColor` 与 `albedo` 之间按 `ramp` 插值，再乘灯光颜色与衰减。主光与每盏附加光各自走同一条 ramp。
- **高光**：`highlight = pow(saturate(dot(N, H)), specPower)`，再取 `smoothstep(specThreshold - specSoftness, specThreshold + specSoftness, highlight)`。`specPower` 把高光收成小块；不设上限时，平板会整面反光。不是 GGX。
- **边缘光**：`pow(1 - saturate(dot(N, V)), rimPower) * rimIntensity`，与灯光无关。
- **描边**：反向外壳，沿世界空间法线外扩 `outlineWidth` 米，`Cull Front`。宽度是世界单位，不随距离保持屏幕像素恒定。
- **环境**：`albedo * ambientColor * ambientIntensity`。shader 不再采样 `SampleSH`，避免场景环境与 Look 重复叠加。
- **逐材质属性**：`_BaseColor`、`_BaseMap`、`_EmissionColor`、`_EmissionIntensity` 属于资产/材质，不由 Look 覆盖。Look 只写共享的风格参数。
- **播放端不应用 Look**：avatar 的 MToon 参数与房间的 PBR 参数完全来自资产；`ToonLookApplier` 只用于展示房间与 `ToonShowcase`。

## 4. 规则

| 编号 | 规则 |
| --- | --- |
| R-LOOK-1 | 预设 id 在项目内唯一；内置预设必须始终可加载 |
| R-LOOK-2 | 数值超出范围时在加载阶段夹到范围内；颜色解析失败时使用默认值并记录警告 |
| R-LOOK-3 | 切换 Look 不得改变场景层级、材质基色或贴图 |
| R-LOOK-4 | 同一场景、灯光与 Look 必须得到相同画面；仅允许抗锯齿与时间相关效果造成像素级差异 |
| R-LOOK-5 | 描边宽度是世界单位；不得声称屏幕像素恒定宽度 |
| R-LOOK-6 | 内置预设至少覆盖暖色室内、冷色夜景、柔和晨光三种气质 |
| R-LOOK-7 | 运行时切换不得每帧重新读取 JSON 或分配新材质 |
| R-LOOK-8 | Look 不得覆盖播放端 avatar 的 MToon 材质或房间的 PBR 材质；逐材质风格只能在资产/材质层设置（ADR-0026） |

## 5. 非目标

- 用 Look 逐材质设置风格参数（一套 Look 只描述一个展示场景的灯光/后处理；逐材质外观属于资产）。
- 屏幕空间描边、法线/深度后处理描边。
- 由 Look 提供卡通贴图、色阶贴图（ramp texture）或手绘阴影贴图。
- 通过 Look 改变几何、灯光位置或相机。

后两项若需要，另立 ADR，不在本规格内偷偷扩展。
