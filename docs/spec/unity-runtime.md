# Unity 运行时规格（v0.1 目标，规范性文档）

依据：ADR-0002（引擎无关的世界核心）、ADR-0004（逻辑优先、有人看才渲染）、ADR-0009（米制与机位）、ADR-0014（四层表现）、ADR-0017（场景组合）。实现：`unity/AIRoom.Unity/`。

本文只约束**运行时**：把已导出的 `.airoom` 包变成可见场景并驱动表现。编辑期 UI、导入向导与库管理的交互见 `editor-ui.md`；编辑操作全部在 WPF 外壳完成，Unity 只提供进程外视口，复用本文第 8 节的离屏渲染模式（ADR-0023）。

## 1. 版本与范围

- Unity **6000.3 LTS**，URP **17.3**，glTFast **6.x**；首个目标平台 Windows x64，再评估 macOS。
- 渲染管线只用 URP 与项目内 shader；不使用 Built-in、HDRP 或自研渲染器。
- 房间只加载一份；多机位共享同一场景、动画与物件状态（R-PERF-6）。
- Unity 层不得成为世界状态的权威。房间、行为、计划与持久化仍在 `AIRoom.Core`；Unity 只读状态并呈现。

## 2. 程序集边界

| 程序集 | 位置 | 职责 |
| --- | --- | --- |
| `AIRoom.Unity.Runtime` | `Assets/AIRoom.Unity.Runtime/Runtime` | 包加载、场景实例化、Look、机位、观察者呈现 |
| `AIRoom.Unity.Runtime.Editor` | `Assets/AIRoom.Unity.Runtime/Editor` | 批处理建场景、截图、构建 Player；只进 Editor，不进 Player |
| `AIRoom.Core` / `Editing` / `Packaging` / `Presentation` | `Assets/Plugins/AIRoom/*.dll` | 由仓库 .NET 工程编译为 netstandard2.1 DLL；不得引用 UnityEngine |

- Runtime 代码不得 `using UnityEditor`。
- Core/Editing/Packaging/Presentation 的 DLL 由 MSBuild 复制到 `Assets/Plugins/AIRoom/`，Unity 侧只消费 DLL，不复制源码。
- 每帧热路径禁止 LINQ、字符串拼接与稳态分配；加载期除外。

## 3. 包加载

1. 用 `AIRoom.Packaging.PackageReader` 打开包并读取 manifest；先跑 `PackageValidator`，校验失败时**不实例化任何对象**，显示错误，不留下半场景。
2. 场景文档是 `scene.airoom.json`，DTO 为 `AIRoom.Core.SceneDefinition`（`SceneInstance` / `SceneLight` / `SceneEnvironment`），由 `PackageReader.ReadScene` 经 `IPackageSource` 读取。已安装包在磁盘上是解包后的目录，Player 用 `DirectoryPackageSource` 提供同一套路径边界校验。
3. 每个 `asset` 每个包只导入一次：glTFast 先加载到隐藏的模板根，再按 `node` 路径取出子树，克隆到实例根下。禁止每个实例重复导入同一文件。
4. `parent` 先解析为实例根，再挂局部变换；不得成环。根实例挂在房间根节点下。
5. 变换：`pos` 米，`rot_euler_deg` 按 **Y-X-Z** 应用，`scale` 每轴 > 0。Unity 左手系与 ADR-0009 一致，不做镜像翻转。
6. `visible = false` 关闭所有 `Renderer`，但实例、锚点与语义引用保留；逻辑仍可引用它。
7. 材质覆盖按 glTF 节点名或材质名匹配；覆盖时克隆材质，禁止改动模板材质，避免同一资产的其他实例被污染。

## 4. 四层与观察者

- **逻辑**：Core 的 World tick、计划与事件，始终运行。
- **行为**：决定角色此刻做什么，始终运行，不依赖相机。
- **身体表现**：骨骼、表情、口型、特效；只在该角色可能被看到时更新。
- **渲染**：仅对已显示的机位渲染。
- Unity 是独立进程：每次播放由 Shell 启动一个本地 Host，Player 轮询 `GET /state` 获得只读快照，并用 `POST /observer` 报告观察者是否在场（ADR-0022）。Unity 层不订阅进程内的 `IWorldListener`，也不反向驱动 Core 状态。
- 无观察者、窗口最小化、被完全遮挡、切到其他虚拟桌面后 ≤ 1 秒停止渲染（R-PERF-9）；用户暂停时窗口暂停卡保持 4 Hz 节流渲染；逻辑照常。
- 窗口可见性由 Win32 判定：`IsIconic`、`DwmGetWindowAttribute(DWMWA_CLOAKED)`，以及前景窗口矩形是否完全覆盖播放器窗口；每 0.4 s 检查一次。停止渲染用 `OnDemandRendering.renderFrameInterval`，最后一帧保留在屏幕上。
- 暂停卡可见时主循环降到 4 Hz 真实渲染，不做 `OnDemandRendering` 跳帧——IMGUI 只在真正渲染的帧上派发事件，跳帧会让暂停卡的恢复/主页/设置/机位按钮全部失效。失焦暂停、隐藏窗口、桌宠/壁纸面仍走 0.35 s 后的硬停帧。Host 轮询与 World tick 照常（R-PERF-12）。
- 暂停或隐藏时音频与身体表现（骨骼、表情、口型、特效）一并停止；恢复时按当前快照 snap，不补播暂停期间的动画，避免恢复瞬间跳变或积压（R-PERF-8/12）。
- 剔除、遮挡、LOD 使用 Unity 现成机制；禁止自研剔除器（ADR-0014）。多机位按已显示机位的视锥并集判断。

### 4.1 身体 clip 播放

- 包根的 `clips.airoom.json`（schema `airoom.clips/1`）把表演里的 `body.clip` id 映射到 `{asset, animation, loop}`。它由编辑器导出时生成（ADR-0024）；缺失、schema 不符或无法解析时记录 `clip_manifest_invalid` 并继续加载，表演回退到程序化姿势。包校验按普通 `.json` 文件核对 manifest。
- 选段沿用 `AIRoom.Presentation.PerformanceSelector`（verb/object/anchor 特异性），与编辑器“匹配预览”和时间轴一致；travel 与 approach 保持程序化走路，不播 clip。
- `asset` 等于当前 Avatar 时使用 Avatar 导入自带的 animation；否则该资产只导入一次并保活到播放器退出，根节点不激活（不渲染、不自动播放）。UniVRM 的 `VrmUtility.LoadAsync` 默认丢弃动画，必须显式 `loadAnimation: true`；GLTFast 使用默认的 legacy 方法。
- 播放使用 legacy `AnimationClip.SampleAnimation`，不创建 AnimatorController（玩家构建不可用，且与房间姿态层竞争）。每次采样后重新应用姿态框架（坐/躺/靠的根变换）；坐姿重新计算腿部 IK；头部视线叠加在 clip 姿势之上。进入/离开 clip 做 0.25 s 姿势空间交叉淡化；一次性 clip 夹在末帧，循环 clip 取模；从中段进入时按段内已过时间初始化。
- 未知 clip id、缺失资产或 animation 名称不存在时，每个组合只警告一次并回退到程序化姿势；这些警告不改变世界状态。
- 没有 clip 命中时，身体仍有常驻的程序化 idle：约 4.8 s 周期的呼吸（脊柱与胸腔合计 < 1°）以及站姿/靠姿的手臂微摆（8.5 s 周期）；坐姿双手留在桌面，不做手臂摆动。姿势每帧从 rest pose 重建后叠加，幅度不累积；clip 播放与走路期间由各自的表现接管，不叠加。

### 4.1.1 面部通道（表情、眨眼、张嘴）

- Avatar 加载后按其代际绑定表情控制器：VRM 0.x 用根节点上的 `VRMBlendShapeProxy`，VRM 1.0 用 `Vrm10Instance.Runtime.Expression`；两者都没有时记录一次日志并停用面部通道，播放继续。
- 每帧驱动四类通道：眨眼（`Blink`）、表情（预设或自定义形态键）、说话嘴形（0.x 的 `A`/`O`，1.0 的 `aa`/`oh`）、以及段内表演的 `expression`。眨眼与嘴形独立叠加在表情之上。
- 时序全部来自 `AIRoom.Presentation.FacialExpressionMapper`，播放器不另写一套阈值：emote 表情保持 2.4 s、淡入淡出 0.18 s、眨眼间隔 2.2–4.8 s、嘴形时长 `clamp(字符数 × 0.09, 1.2, 3.5)` s。`say` 只驱动张嘴节奏，不读音频、不做音素对齐。
- `emote` / `say` 是 0 秒段，播放器只在快照的 `self.last_emotion_at` / `self.last_say_at` 发生变化时触发；打开播放器时已有时间戳只作为基线，不补播。
- 表情优先级：段内 `expression` > 最近一次 emote（2.4 s 内）> 中性。模型没有对应形态键时静默跳过；VRM 0.x 没有惊讶预设，`surprised` 按自定义形态键名查找。
- 自定义通道名在绑定时按模型实际声明的通道做**大小写不敏感**解析（0.x 遍历 `BlendShapeAvatar.Clips` 的 Unknown 组，1.0 遍历 `ExpressionKeys` 的 custom 键），因为两代 SDK 的键比较都是序数敏感：模型把通道命名为 `Surprised` 时，预设 `surprised` 仍能命中；模型没声明的名字才回退到新建键并静默跳过。
- 每帧调用使用预分配的列表与结构体，不产生托管分配；VRM 1.0 的 `SetWeight` 只接受模型已定义的键。

### 4.2 UI 文案与本地化

- 播放器与编辑器视口的 UI 文案（暂停层、加载卡、错误卡、桌宠/壁纸菜单）全部来自 `Resources/AIRoomStrings/<language>.json`；这些文件是 Shell `Localization/<language>/Strings.json` 的生成副本，由 `tools/export-unity-strings.py` 同步，`X-I18N-02` 逐键断言两边一致。
- Shell 启动播放器或编辑器视口时传 `--language <code>`，取 Shell 当前解析出的语言；独立运行未传时按 `Application.systemLanguage` 解析。语言解析与回退由 `AIRoom.Presentation.UiLocalization` 实现，规则与 Shell 相同：精确匹配 → `zh-*` 到 `zh-CN` → `en`；缺失键显示键名并只记录一次。
- 房间名、区域/物件标签、生活日志、Agent `say` 文本等作者内容不翻译，原样显示。内部诊断日志（`[AIRoom]` 前缀、问题码）与命令行保持英文；与播放叠加层共用的用户可见消息随界面语言，因此同一行日志可能包含本地化文案（ADR-0010）。
- IMGUI 字体按语言选择系统字体回退链（日语 Yu Gothic UI / Meiryo UI，韩语 Malgun Gothic，繁体 Microsoft JhengHei UI，简体 Microsoft YaHei UI，英语 Segoe UI），保证五语字符都有字形。
- 窗口面不绘制常驻状态面板、FPS 或操作提示；房间画面保持干净，只保留暂停层、加载页与错误卡。包与场景警告写入 `Player.log`，不占用画面。快照的 `WorldSnapshot.Cursor` 始终是 Host 当前的世界时间（即使有活动进行中），播放端据此推进 clip 与动画。

### 4.3 启动加载与首帧

- Player 启动时窗口保持隐藏，直到加载页已经绘制并呈现；加载页绘制后写入 ready 标记文件，Shell 收到后才最小化（最多等待 4 s，窗口、桌宠与壁纸面同一信号）。用户不会看到 Unity 首帧前的白色空窗，也不会在引擎启动期间先看到桌面。
- Player 从第一帧起就绘制加载页：全屏渐变底色、房间标题、当前加载阶段和进度条，不显示空黑窗口或先弹一个与背景割裂的卡片。桌宠与壁纸面使用同一套加载页的紧凑布局。
- 进度条只走过真实加载阶段（校验房间包、导入场景与资产、创建机位、加载角色、加载动作、加载音频），阶段完成时前进，不按时间伪造，也不回退。阶段文案与标题全部来自五语目录。
- 资产加载完成后先等待第一份 `GET /state` 快照（最多 1.2 s；Host 不可达时按超时继续），再开始把加载页淡出。这样淡入后的第一帧是当前姿势与当前机位，不暴露默认姿势或半成品画面。
- 默认以 0.55 s 平滑淡出加载页，同时露出房间；淡出期间忽略 Esc、机位键和自动暂停，避免对看不见的层操作。`reduce_motion` 开启时取消进度条高光和滑入动画，淡出缩短到 0.12 s。
- 加载失败时直接切换到错误卡并保留退出按钮，不播放淡出；错误卡不显示进度条。

## 5. 机位

- 机位来自 room 的 `cameras[]`；每个机位是场景中的一台 Camera，共用同一份房间。
- 播放默认停在 `primary`（没有标记时 `cameras[0]`）。`RuntimeCameraDirector` 把相邻 `GET /state` 快照的差异转成段、视线与物件状态事件，驱动 `AIRoom.Presentation.CameraDirector` 执行 `cues[]`；手动数字键、`[` / `]` 或 `C` 的切换在下一次世界事件前优先。
- 同时显示的视图总渲染面积 ≤ 3840×2160（R-PERF-20）；超出时降每路分辨率或刷新率，不复制场景。
- 监控墙（`MonitorWall`）最多 9 路：每台机位渲染到独立 `RenderTexture`，叠加层按 1x1、2x1、3x1、2x2、3x2、4x2、3x3 把画面无缝铺满，没有边距、缝隙或标签。房间机位超过 9 个时，最后一格替换为当前活动机位；其他格保持固定机位。窗口面点击任一格把该机位设为活动机位并退出监控墙；壁纸面只显示，不接受点击。总渲染面积按 R-PERF-20 统一缩放。
- 监控墙与单画面使用同一场景实例、同一份世界状态和音频；切换只改相机目标与叠加层，不重新加载（R-PERF-7）。
- 编辑器的自由观察相机（`OrbitCamera`）不属于场景文档，不导出、不写入机位。
- 当前展示场景使用 `resources` 里的固定参数定位；正式机位由 Core 的机位数据驱动。

## 6. 渲染与材质路径

- 材质按资产声明选择，加载后不做统一替换（ADR-0026）：
  - VRM 0.x `VRM/MToon` 与 VRM 1.0 `VRMC_materials_mtoon` → `AIRoom/MToonURP`；主色/暗色、明暗分界、接收阴影率、边缘光、MatCap、自发光、描边、Alpha/Cull 与 UV 动画等 MToon 参数全部逐材质保留。VRM 1.0 的 shadingShift/toony 按 MToon10 的 ramp 窗口换算，描边宽度按米制缩放，MatCap/rim 合成、描边宽度贴图 G 通道与 UV 动画遮罩 B 通道按 1.0 语义切换。
  - glTF PBR → glTFast 的 URP PBR；场景带 `look` 块时，按作者声明转换为 `AIRoom/Toon`，保留基色、贴图、法线、发光、alpha 裁剪与剔除模式（`look-profiles.md` §2.1）。
  - 未标注的 glTF unlit → `UniGLTF/UniUnlit`，保持原样。
- Look 写入场景导入材质时只改着色模型，不覆盖逐材质基色、贴图与发光；avatar 材质任何情况下都不写入。字段与语义见 `look-profiles.md`。
- MToon 描边跟随资产设置（世界/屏幕宽度模式与颜色模式）。`AIRoom/Toon` 展示材质的描边使用反向外壳、宽度为世界单位米；硬法线立方体在棱角处可能断开，这是已知限制。
- 灯光与环境来自 `scene.airoom.json`：最多 32 盏非环境灯；环境色、雾、曝光映射到 URP；不做实时 GI。
- 后处理只用 URP Volume（Bloom、Color Adjustments、Tonemapping）；禁止自定义后处理栈。
- 颜色空间固定 Linear；Player 与 Editor 必须一致。
- `AIRoom/MToonURP` 必须进入 Always Included Shaders；shader 缺失时按 unlit/PBR 回退并记录警告，不得静默输出粉色材质。

## 7. 性能与验证

- 验收基准见 `performance.md`：1080p 60 fps、单房间 ≤ 200k 三角形、≤ 300 draw call、≤ 4 盏动态灯。
- 每个里程碑至少验证：Editor 内 Play、Windows Player 构建、无观察者时停止渲染。
- 批处理验证入口（藏于 `BuildShowcase`）：
  - `AIRoom.Unity.Editor.BuildShowcase.Capture`：渲染一帧到 `Logs/airroom-showcase.png`。
  - `AIRoom.Unity.Editor.BuildShowcase.BuildWindows`：构建 `Builds/Windows/AIRoomShowcase.exe`。
- shader 变体缺失、粉色材质、全黑画面、Player 与 Editor 不一致都算阻断缺陷。

## 8. 编辑器视口模式（`--editor-viewport`）

启用后 Player 不启动 Host、不加载角色与世界状态、不显示 HUD；它只加载一个预览包目录，创建编辑相机并离屏渲染（ADR-0023）。播放（窗口/桌宠/壁纸）与编辑器视口共用同一份包加载、场景构建、Look 与后处理代码。

启动参数：

| 参数 | 含义 |
| --- | --- |
| `--editor-viewport` | 进入本模式；与 `--host` 互斥 |
| `--package <dir>` | 预览包目录（必填） |
| `--control-port <n>` | Shell 监听的 loopback 控制端口（必填） |
| `--token-file <path>` | 一次性令牌文件（必填，权限只读当前用户） |
| `--frame-map <name>` | 共享内存名（必填） |
| `--language <code>` | `en`/`zh-CN`/`zh-TW`/`ja`/`ko`；Shell 传入当前 UI 语言，缺省跟随系统 |
| `-logFile <path>` | Unity 日志 |

缺参数、令牌不匹配、共享内存打不开或包加载失败时，向控制通道发 `error` 并以非零码退出，不得留下半场景。

### 8.1 帧传输

Shell 创建命名共享内存与配套命名互斥体（名字为共享内存名 + `.lock`），容量按 `2048×1280` 预留。布局小端、固定：

- 头 64 字节：`magic`（int32，`0x41495256` = "AIRV"）、`version`（int32，1）、`slotCount`（int32，3）、`maxWidth`、`maxHeight`、保留；`writeSequence`（int64）、`latestSlot`（int32）、保留。
- 槽 `i` 位于 `64 + i × slotStride`，`slotStride = 64 + maxWidth × maxHeight × 4`。槽头 64 字节：`sequence`（int64）、`width`、`height`、`stride`（int32）、保留、`timestampUtcTicks`（int64）、保留。
- 像素从槽 + 64 开始，BGRA32、自上而下、行紧密排列（`stride = width × 4`）。

写入方每次在互斥体内选下一个槽，写像素与槽头，最后递增 `sequence` 并更新 `latestSlot`；读取方在互斥体内复制 `latestSlot` 指向的完整帧。绘制只读取 `sequence` 变化的帧；连续相同序号的帧不重复上传纹理。像素 alpha 恒为 255。

### 8.2 控制通道

Player 作为 TCP 客户端连接 `127.0.0.1:<control-port>`，首行是握手：

```json
{"type":"hello","token":"<令牌>"}
```

Shell 校验后回 `{"type":"welcome"}`；失败直接断开，Player 退出。之后每行一条 JSON：

| 方向 | 消息 | 字段 |
| --- | --- | --- |
| Shell → Player | `camera` | `x,y,z`（eye，米）、`tx,ty,tz`（target）、`fov`（水平视场角，度） |
| Shell → Player | `resize` | `width,height`（像素，>0） |
| Shell → Player | `grid` | `visible`（bool）、`step`（米，>0，最小 0.1）；网格可见性与间距 |
| Shell → Player | `reload` | 无；重新读取同一预览目录 |
| Shell → Player | `shutdown` | 无；正常退出 |
| Player → Shell | `ready` | 首次场景构建完成 |
| Player → Shell | `reloaded` | 重载完成 |
| Player → Shell | `error` | `message`；随后退出或保持不可用 |

Shell 以 ≤ 60 Hz 节流发送 `camera`，读回最多 30 Hz；`reload` 去抖 200 ms。Player 不发送逐帧消息。

### 8.3 渲染与相机

- 编辑相机由 Shell 全权控制；Player 不保存相机、不写回任何文档。水平 FOV 按 `vertical = 2·atan(tan(horizontal/2) / aspect)` 转换为 Unity 的 `Camera.fieldOfView`，近裁剪 0.03 m、远裁剪 500 m，与 WPF 视口一致。
- 背景使用场景环境色（与播放一致），不透明；不使用天空盒。
- 按需渲染：收到 `camera`/`resize`/`reload` 后渲染，并继续渲染到异步读回全部完成；无变化时不渲染。
- 网格与坐标轴在本模式下由 Unity 绘制，参数与代理视口一致：间距取编辑器 `grid_size`（最小 0.1 m，整米线为主网格），范围 x/z 各 −4..10，原点三轴长 1.1 m。游戏视图与网格开关切换时 Shell 发 `grid` 同步。
- 分辨率由 Shell 指定，单边不超过 2048×1280。默认按 DPI 像素计算后乘 0.75，最低 640×360。

### 8.4 失效与回退

- Player 进程退出、`error` 或 5 s 内没有 `ready` 时，Shell 关闭客户端并退回代理视口；编辑器不弹模态框，只在控制台与状态栏记录原因。
- 失败后有 5 s 冷却；冷却结束后的下一次文档变更自动重启渲染器，收到 `ready` 后清零失败计数。连续失败三次后本次编辑会话不再自动重试，重新打开项目即恢复。
- 渲染器崩溃不得影响项目文档、撤销栈和保存；预览包写入失败时保留上一帧并记录错误。

### 8.5 验收

- 1280×720 下拖动相机与 gizmo：读回 ≥ 30 fps 持续 10 s，编辑器 UI 不卡顿。
- 停止操作后不再产生新帧（`writeSequence` 不变）。
- 修改物件位移、灯光颜色或材质覆盖后 500 ms 内视口反映变化，且不触碰项目文件。
- 杀掉 Player 后视口回退到代理几何，再次修改文档可自动重启并恢复真实渲染。
- 试玩与视口渲染可先后进行，不共享 Host；退出试玩后视口仍可用。

## 9. 当前状态（非规范）

已实现（播放竖切片）：

- URP 资产、URP 场景、Linear 色彩空间；
- `AIRoom/Toon` 前向/描边/阴影/深度通道；
- `AIRoom/MToonURP`：VRM 0.x MToon 与 VRM 1.0 / MToon10 逐材质参数、URP 主光/附加光/阴影/MatCap/描边/Alpha/Cull/UV 动画，五个 pass 共用参数 CBUFFER；
- Avatar 按 GLB JSON 中的 `VRM` / `VRMC_vrm` 扩展分流到对应 UniVRM 导入器；两种 MToon 均经 `AirRoomVrmMaterialGenerator` / `AirRoomVrm10MaterialGenerator` 直建材质，房间 glTF 默认保持原生 PBR，仅在场景显式声明 `look` 时转换为 `AIRoom/Toon`；avatar 材质永不参与转换（ADR-0026）。VRM 1.0 导入器固定关闭内嵌动画，1.0 Avatar 自带动画 clip 不导入；
- 三套 Look JSON 与运行时切换（仅展示房间/`ToonShowcase`）；
- 程序化 toon 展示房间、轨道相机、后处理；
- 批处理渲染截图与 Windows Player 构建；
- 从已安装目录读取房间与 `scene.airoom.json`，校验失败时不实例化；
- glTFast 按资产导入一次、按节点克隆；无网格节点用可读占位体积；
- 房间机位、灯光/环境、占位角色（位置、姿态、朝向）；
- 播放端镜头导演：快照差异驱动 cue 切镜，默认停在 primary，手动机位在下一次世界事件前优先；
- 播放端音频：环境音淡入淡出、房间音效与表演 `sounds[]` 的 start/end/gaze/state/micro 触发、全局音量与静音（`M`、`-`/`=`，跨会话保存）；当前为 2D 混音；
- VRM Avatar 加载、坐/躺/靠姿态与腿部 IK、视线、程序化走路、常驻呼吸与手臂微摆；
- 面部通道：程序化眨眼、段内表情绑定、emote 情绪表情与 say 说话嘴形（VRM 0.x 与 1.0 双代际）；
- 表演绑定的身体 clip：`clips.airoom.json` 解析、Avatar 资产与外部资产的 legacy 采样、交叉淡化与姿态/IK 合成（ADR-0024）；
- 窗口表面播放、暂停、机位切换、观察者上报与截图验证；
- 监控墙：最多 9 路机位同屏，窗口与壁纸面共用同一套无缝布局；点击画面切换活动机位；`V`（窗口）或 `Ctrl+Alt+V`（壁纸）切换；
- 无观察者/遮挡/最小化/其他虚拟桌面时停止渲染，用户暂停时暂停卡保持 4 Hz 渲染循环：Win32 可见性检测、暂停卡保留、音频与身体表现暂停、恢复时 snap；
- 播放器设置覆盖层：通用/运行时/房间设置三页；显示模式、画质预设与渲染缩放/MSAA/后处理抗锯齿/纹理质量/各向异性/阴影六项高级图形项、垂直同步、帧率上限、失焦暂停、自由视角（`camera_navigation`，默认关闭）、主音量与静音即时应用；设置页打开时保持渲染，`Esc` 先关设置页；
- 作者 `settings.airoom.json` 的运行时应用：9 个白名单绑定、`requires` 禁用与原因、修改标记、分组/整页恢复、房间设置搜索；绑定变更即时作用于镜头、环境音/音效与提示；
- 播放器内的改动写入 `state/runtime-pending.json`，由 Shell 合并进 `settings.json`（`settings.md` §3.4）；
- 窗口面失焦暂停（`pause_on_focus_loss`）与无边框/全屏下 2 秒无操作自动隐藏鼠标；
- 窗口面自由视角（`camera_navigation`，默认关闭）：左键拖拽环顾、`Ctrl`+左键环绕、右键拖拽环顾、中键平移、滚轮缩放、`WASD`/`QE` 移动（`Shift` 加速）、`R` 回到作者机位；机位限制在房间包围盒内，手势期间自动导演让位；
- Shell 播放按钮启动独立 Host + Player，退出后优雅停止 Host（`POST /shutdown`）并恢复 Shell。

未实现：

- 动画事件（clip 内的回调点）；
