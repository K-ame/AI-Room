# AI Room

[English](README.md) | **简体中文** | [繁體中文](README.zh-TW.md) | [日本語](README.ja.md) | [한국어](README.ko.md)

[![CI](https://github.com/K-ame/AI-Room/actions/workflows/ci.yml/badge.svg)](https://github.com/K-ame/AI-Room/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](LICENSE)

**一个让 AI 角色居住的房间编辑器。**

你建房间、捏角色，AI 自己搬进来，决定今天做什么。你是看客，不是操作员。

AI Room 是一个 Windows 桌面应用。同一个应用编辑、保存、导出房间，也打开、导入、播放它们——没有单独的运行时产品。房间以**项目**（一个文件夹）的形式编辑，导出为**包**（`.airoom`，一个不含代码、格式开放的不可变 zip）。编辑器导出的东西，就是播放器打开的东西。

> AI Room 仍在早期开发中，但完整闭环已经在真实项目上跑通：建一个房间，导出、安装，然后看着 AI 在里面生活。

## 你能做什么

**建一个房间。** 导入 glTF/GLB 房间与 VRM 角色，用带吸附的手柄摆放和变换物件，添加灯光与机位，把表演绑定到物件与锚点，编排环境音与音效，边编辑边校验。编辑器提供层级、检查器、控制台、撤销/重做，以及一个由内嵌 Unity 播放器实时渲染项目的视口——播放器不可用时回退为代理几何体。

**带一个角色进来。** VRM 0.x 与 VRM 1.0 角色连同作者做的 MToon 材质一起载入；房间保持原生 glTF PBR 着色。作者声明的角色许可会写进包的清单。身体从世界快照摆姿势，并跟随房间的表演 clip。

**决定怎么被观看。** 最多九路机位可以铺成监视墙，共享一份场景与一份世界状态。只有有人观看时房间才渲染；移开视线，渲染就停，而 AI 的世界照常继续。

**让它住在桌面上。** 同一个房间可以在窗口里播放，变成无边框桌宠，或挂到资源管理器之下的桌面壁纸——有托盘图标与全局快捷键。切换呈现面不会重载场景，世界状态从当前时刻继续。

**让你的 AI 搬进来。** AI 面前没有动作菜单。它观察房间，提交几个带时间段的步骤；房间、身体和机位负责执行。本地的 Host 进程掌握唯一的真相——角色在哪、在做什么、房间是什么样——并通过 HTTP API 对外提供。`airoom-mcp` 把同一套 API 适配为 MCP，`airoom-agent` 是实现客户端一侧契约的参考唤醒客户端。没人观看时，生活照常继续。

**在终端里跑完整条流水线。** 作者或 Agent 需要的每一步都不需要点 UI：

```bash
airoom-edit export  --project <dir> --out <file-or-dir>
airoom-edit install <package> --library <dir>
airoom-edit play    <room-id> --surface window|pet|wallpaper --seconds 30
```

`export` 执行与编辑器相同的校验与确定性打包。`play` 启动与外壳相同的 Host + Unity 播放器组合，并在标准输出上返回一个 JSON 结果。

## 工作原理

- **世界核心**（`AIRoom.Core`）是没有引擎依赖的纯逻辑：时间、角色状态、房间状态与表演的唯一真相。
- 本地 **Host** 进程提供 HTTP API、持久化、事件出口与库；Agent 通过 HTTP 或 MCP 与它对话。
- **Windows 外壳**（WPF）提供 Home/库、设置与场景编辑器。
- **Unity** 只在有人观看时渲染房间。播放由进程外 Host 的只读快照驱动，所有机位共享同一份场景与世界状态。

接着读：[`docs/architecture.md`](docs/architecture.md)，然后 [`docs/spec/`](docs/spec/)。

## 开始使用

需要 .NET 10 SDK，不需要别的东西——不用装 Unity，也不用 API key。

```bash
dotnet build AIRoom.sln -c Release
dotnet run --project tests/AIRoom.Tests -c Release -- --strict
```

运行桌面应用：

```bash
dotnet build src/AIRoom.Shell/AIRoom.Shell.csproj -c Release
dotnet run --project src/AIRoom.Shell/AIRoom.Shell.csproj
```

然后跟着[`docs/quickstart.md`](docs/quickstart.md)走：新建或导入一个房间，导出并播放。快速上手也覆盖 HTTP observe/plan API、MCP 适配器与参考唤醒客户端。

分发的 Windows 应用自带独立 Unity 播放器；终端用户不需要安装 Unity 或 .NET SDK。要改 Unity 部分的贡献者需要 Unity **6000.3.28f1**、URP 17.3.0 与 glTFast 6.20.0——见 [`unity/AIRoom.Unity/README.md`](unity/AIRoom.Unity/README.md)。`powershell -ExecutionPolicy Bypass -File tools\package-windows.ps1` 组装完整的 Windows 应用。

## 项目状态

编辑器的完整闭环与 Agent 全链路已经在真实项目上工作：打开房间、编辑、导出、安装，并在每一种呈现面上播放——既能用 UI，也能只用 `airoom-edit`。

- 真实 Agent 验收已覆盖安装后的播放器：暂停层与通用、运行时、房间三个设置页。
- 安装后的整机包已完成一次整机验收，`editor-ui.md` 第 9 节清单全部勾选：首次运行的 Home 与本地库、编辑器往返、三种呈现面、四层设置与作者设置页、导入/导出校验，以及真实 Agent 端到端。
- 运行时线、场景编辑器、三种呈现面、监控墙、运行时与高级图形设置、Agent 创作 CLI 与全链路播放 CLI 均已实现，并由 285 项可执行规格覆盖。


## 仓库结构

```
docs/                    架构、规范
schemas/                 工具与房间 JSON schema
samples/                 示例房间、项目、提示词与唤醒循环
src/AIRoom.Core          世界核心（netstandard2.1，零依赖）
src/AIRoom.Editing       文档、命令、撤销/重做、推断
src/AIRoom.Packaging     项目与包格式、校验器、库
src/AIRoom.Presentation  表演选择、cue、镜头导演
src/AIRoom.Settings      分层设置、项目覆盖、作者声明
src/AIRoom.Host          本地守护进程（HTTP API、持久化、事件出口）
src/AIRoom.Mcp           stdio MCP 适配器
src/AIRoom.Agent         参考唤醒客户端（OpenAI 兼容）
src/AIRoom.Edit          面向 Agent 的创作与全链路 CLI（airoom-edit）
src/AIRoom.Shell         Windows 外壳（WPF）：Home/库与场景编辑器
unity/AIRoom.Unity       Unity 6.3 运行时切片：播放、MToon、监控墙
tests/                   可执行契约测试（不需要测试框架）
tools/                   构建辅助（Unity 插件同步、应用图标、打包）
```

`AIRoom.Shell` 只支持 Windows，不在 `AIRoom.sln` 中；CI 在 `windows-latest` 上单独构建它。

## 文档

- [`docs/architecture.md`](docs/architecture.md) — 结构与边界。
- [`docs/spec/`](docs/spec/) — 规范行为。
- [`docs/quickstart.md`](docs/quickstart.md) — 第一次运行。

## 许可

代码：Apache-2.0（见 [`LICENSE`](LICENSE)）。资产各自携带许可。第三方声明：[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。
