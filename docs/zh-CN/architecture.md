# 架构总览（v0.1）

这份文档只讲**结构与边界**。行为细节在 `docs/spec/`。

`ADR-00xx` 引用指向内部架构决策记录，不随本仓库发布。

## 1. 一句话

AI Room 是一个像 Wallpaper Engine / RPG Maker 那样的**编辑器与播放器**：既能**打开、下载、导入并播放**房间，也能**编辑、保存、导出**房间。
房间让用户自己的 Agent 住进去。**世界的真相是一份与引擎无关的逻辑状态**；渲染、身体、视线只是这份状态的“演出”，只在有人看时才运行。

## 2. 产品形态：播放器与编辑模式同体（ADR-0008）

```
        创作者                                        使用者
   ┌────────────────┐                          ┌────────────────┐
   │  编辑模式       │   导出                   │  播放器         │
   │  创建·编辑·保存 │ ───────▶  .airoom 包  ───▶│  打开·运行      │
   │  导入素材       │  (不可变，可分发)   导入  │  库·下载(后期)  │
   └───────┬────────┘                          └───────┬────────┘
           │ 读写                                       │ 安装/打开
      项目（文件夹，可编辑）                        库（已安装的包）
```

- **项目**：磁盘上的可编辑文件夹（文本为主，适合 Git）。**包**：由项目导出的 `.airoom` zip，不可变、可校验、可分发。**库**：已安装包的目录。
- **默认启动 Home / Library**，不直接进入 3D 编辑器；Home 播放、编辑与设置的完整外壳见 `docs/spec/editor-ui.md`（ADR-0019）。
- 播放有三种呈现面：正常窗口/全屏、桌宠小窗、桌面壁纸；三者共享同一份运行时、场景与世界状态，不是三个播放器（ADR-0021、`docs/spec/presentation-modes.md`）。
- 编辑模式是应用的**运行时功能**，不是 Unity Editor 脚本，创作者不需要安装 Unity。
- **往返保证**：编辑模式导出的包，播放器打开后得到的逻辑房间必须与编辑时一致（有测试）。
- 创意工坊（后期）的条目就是一个包；订阅的条目进入库。格式不需要为 Steam 改变。

## 3. 分层与依赖方向

```
   Agent（用户自己的，进程外）
        │  MCP（stdio）或 HTTP
   airoom-mcp   薄适配器                               src/AIRoom.Mcp
        │  本地 HTTP（127.0.0.1 + 令牌）
   airoom-host  常驻进程：接口层·持久化·事件出口·查看器   src/AIRoom.Host
        │  直接引用
   AIRoom.Core  World Core：世界状态·计划队列·调度·日志·事件   src/AIRoom.Core
        ▲                      ▲                      ▲
        │                      │                      │
   AIRoom.Editing        AIRoom.Packaging        IWorldListener（唯一接缝）
   编辑模型：文档·命令·    包与项目：格式·校验·       │
   撤销·迁移·推断接口      构建·读取·库               ▼
                                              引擎适配层（Unity）
                                              身体层·镜头·运行时 UI
```

**依赖只能向下或向 Core。** Core 不认识任何其他项目；Editing、Packaging 与 Presentation 只依赖 Core；Settings 只依赖 BCL。Host 依赖 Core 与 Packaging；Shell 依赖 Core、Editing、Packaging 与 Settings；`AIRoom.Edit` 依赖 Core、Editing、Packaging 与 Settings，只负责 CLI 的 IO、参数解析与播放进程启动；Unity 层依赖它们全部，并通过 `IWorldListener` 订阅 Core、通过 Host 的 `POST /observer` 报告观察者在场。

## 4. 项目与职责

| 项目 | 目标框架 | 职责 | 禁止 |
| --- | --- | --- | --- |
| `AIRoom.Core` | netstandard2.1，C# 9 | 房间模型、校验、计划与调度、日志、事件、快照、监听器接缝 | 引用 UnityEngine / System.Text.Json / 任何 NuGet；读系统时钟（除 `Clock.cs`）；随机数；IO |
| `AIRoom.Editing` | netstandard2.1，C# 9 | 房间文档、编辑命令、撤销重做、规范化、迁移、推断接口与默认规则推断 | 引用 UnityEngine/UnityEditor；IO；任何 NuGet |
| `AIRoom.Packaging` | netstandard2.1，C# 9 | 项目与包的格式、`PackageValidator`、包的构建与读取、库管理；JSON 经 `IJsonCodec` | 引用 UnityEngine；任何 NuGet；把不受信任的路径直接用于文件系统 |
| `AIRoom.Presentation` | netstandard2.1，C# 9 | 引擎无关的表演选择、cue 匹配与镜头导演（`PerformanceSelector`、`CueMatcher`、`CameraDirector`） | 引用 UnityEngine；改变 Core 状态；运镜；随机数；IO 与网络 |
| `AIRoom.Settings` | net10.0 | 四层设置模型与持久化、项目覆盖、作者声明校验、绑定白名单与解析（`AppSettingsStore`、`ProjectSettingsStore`、`AuthorSettingsValidator`、`AuthorSettingsResolver`） | 引用 WPF/Unity；执行作者声明；网络或遥测；改变 Core/Host 契约 |
| `AIRoom.Edit` | net10.0 | 创作计划 CLI（`airoom-edit`）：读取计划与项目、经 `AuthoringExecutor` 调用编辑命令、校验后原子落盘；`export` 生成包、`install` 装入库、`play` 启动本机 Host + Player；`apply` 持有会话锁 | 直接改 DTO 或 JSON 字段；网络；读取 Host 令牌内容；调用模型；任何 NuGet |
| `AIRoom.Host` | net10.0 | HTTP 接口、令牌与安全、持久化、事件出口、查看器、演示 Agent、`AirJson`、`SystemTextJsonCodec` | 引用 NuGet 包（只用 BCL）；改变 Core 的行为 |
| `AIRoom.Mcp` | net10.0 | stdio MCP 服务器，转发三个工具 | 持有状态；写标准输出（除 JSON-RPC） |
| `AIRoom.Tests` | net10.0 | 可执行规格（契约测试） | 依赖 NuGet 测试框架（零依赖，任何 agent 与 CI 都能直接运行） |

此外还有 Unity 层：`AIRoom.Unity.Runtime`（播放器）、`AIRoom.Unity.EditorMode`（编辑模式的运行时 UI）、`AIRoom.Unity.Library`（库管理 UI 与下载，后期）。

## 5. 核心机制

**计划与段（Plan → Segment）。** Agent 提交 1–5 个带时长的步骤；World 把步骤展开为段（移动、使用、停留……），按时间顺序执行。Agent 不参与执行过程，所以唤醒可以很稀疏、很便宜。

**逻辑优先、看时才演（ADR-0004）。** 无人看时只有 Core 和接口层在跑，AI 的生活以逻辑状态继续。有人看时，引擎端订阅 `IWorldListener`，把当前段与位姿恢复成画面。因此 Core 完全不知道“画面”。

**只告知，不下指令。** 事件（观察者来了、活动结束、时段变化）只是信息；AI 是否反应由 Agent 决定。核心只设“稀少”护栏（走近镜头的冷却）。

**包是不受信任的输入（ADR-0005、0008）。** 一切来自包的路径、大小、类型、内容，使用前都要过 `PackageValidator`。包里只有数据，没有代码。

## 6. 公共契约（改动需要 ADR）

1. `Models.cs` 里的 DTO：字段名与含义（以及它们对应的 JSON 形状）。
2. `schemas/tools.json`：三个工具的名称、参数、描述。
3. `schemas/room.schema.json`：房间描述文件格式（含版本号 `airoom.room/0.2`）；`airoom.scene/0.1` 见 `docs/spec/scene-composition.md`。
4. `docs/spec/package-format.md`：包与项目的格式、清单字段、校验规则、原因码。
5. `docs/spec/host-api.md`：端点、状态码、错误体、安全规则。
6. `docs/spec/audio.md`：音频声明与播放边界（v0.2 目标）。
7. `docs/spec/agent-wake.md`：Agent 唤醒契约（v0.2 目标）；v0.1 客户端自己的唤醒循环、`plan_id`、revision 与 hint 休眠见 `docs/spec/agent-client.md`。
8. `docs/spec/operations.md`、`docs/spec/performance.md`：数据与诊断、分发、资源预算。
9. `docs/spec/mcp-shim.md`：MCP 适配器使用的协议修订（2026-07-28）、请求元数据、方法、错误码与结果形状。
10. `IWorldListener`、`IEditCommand`、`IPackageSource`、`IJsonCodec`、`IInferenceProvider`：各层接缝。
11. `docs/spec/editor-ui.md`、`docs/spec/settings.md` 与 `schemas/settings.schema.json`：Home/Editor/Runtime 的模式与布局、四层设置、作者声明文件 `settings.airoom.json` 与绑定白名单。
12. `docs/spec/authoring.md`：编辑期 Agent 创作与全链路接口——计划格式、操作词汇表、`export` / `install` / `play`、错误码、落盘与并发锁（ADR-0025）。

## 7. 横切关注点

- **负载预算。** 无人看时的常驻成本必须低：Host 的 tick 只做 O(队列长度) 的工作，不分配大对象；快照写盘不超过每 30 秒一次。
- **确定性与可测试。** 时间只走 `IClock`；Core 无随机；包的导出可复现（相同内容逐字节相同）。
- **数据即内容。** 房间、角色能力声明、包里的一切都是纯数据，以便安全分发。
- **平台隔离。** Steam 等平台代码放在独立程序集，通过接口调用，不进入核心路径（ADR-0007）。
- **本地优先。** 零遥测、无账号、默认不联网；数据、日志、崩溃转储都在本机（ADR-0013）。
- **一份房间，多路观看。** 房间只实例化与模拟一份；多台机位共享同一场景、动画与物件状态并实时同步。禁止每机位复制场景或各跑一套状态。剔除与 LOD 使用 Unity 现成机制；镜头外只停身体表现与渲染，逻辑与行为继续（ADR-0009、ADR-0014、R-PERF-6~8）。

## 8. 目录结构

```
AIRoom/
  docs/                     architecture · spec/ · adr/
  schemas/                  tools.json · room.schema.json · settings.schema.json（契约）
  samples/                  示例房间 · 场景组合项目（projects/studio_01）· 提示词 · 唤醒脚本
  src/AIRoom.Core/          World Core
  src/AIRoom.Editing/       编辑模型
  src/AIRoom.Packaging/     包与项目
  src/AIRoom.Presentation/  表演选择与镜头导演（纯逻辑，无引擎）
  src/AIRoom.Settings/      四层设置、项目覆盖与作者声明校验（纯逻辑，无 UI）
  src/AIRoom.Edit/          创作计划 CLI（airoom-edit）
  src/AIRoom.Host/          常驻进程
  src/AIRoom.Mcp/           MCP 适配器
  tests/AIRoom.Tests/       契约测试（可执行规格）
```

## 9. 范围与非目标

以下事项是**明确不做**的，不预留隐藏开关：

- 远程观看、多设备同步、移动端。Host 只监听 loopback。
- 内置 AI。Agent 永远是用户的外部进程（ADR-0003）。
- 生命值、饱腹值等生命体征层或任何内置需求模型。需要状态时由外部 Agent 自己维护，房间不预设“该做什么”。
- 内置音频、语音素材与 TTS 合成。只提供播放能力，素材由作者导入（ADR-0011）。
- 遥测、账号、使用统计、自动上传崩溃报告（ADR-0013）。
- 包内代码、插件执行。包是不受信任的纯数据（ADR-0005）。
- Windows 服务/系统守护进程、Steam 环境下的自更新。
- 为每台机位复制房间、角色或动画，或让各机位各跑一套世界状态。多路画面必须共享一份场景（ADR-0009）。
- 自研渲染器、剔除器或动画调度器；视锥/遮挡剔除、LOD 与批处理使用 Unity 现成机制（ADR-0014）。
- 早期版本不做在线创意工坊、收藏、在线发现、评分/评论、账号或云同步；UI 不显示空壳入口（ADR-0019）。
- 作者设置不执行脚本、插件或表达式，也不能绑定白名单之外的任意行为（ADR-0018）。

