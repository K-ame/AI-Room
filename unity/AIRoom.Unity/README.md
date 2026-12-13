# AI Room Unity 展示工程

这是 AI Room 的 Unity 运行时切片：验证 URP 渲染路径、Look 预设、机位和构建链，也是 Windows Shell 调用的播放器实现。

`ToonShowcase` 是程序化的渲染验证场景；实际播放由 `AIRoomPlayer` 读取已安装的 `.airoom` 包，按 `scene.airoom.json` 实例化 glTF 资产、机位、灯光与环境。VRM 角色保留自带的 MToon 材质，房间 glTF 保持原生 PBR（ADR-0026）。

规格见 [`docs/spec/unity-runtime.md`](../../docs/spec/unity-runtime.md) 与 [`docs/spec/look-profiles.md`](../../docs/spec/look-profiles.md)。

## 环境

- Unity **6000.3.28f1**（Unity Hub 安装，激活 Personal 许可证）
- URP **17.3.0**
- glTFast **6.20.0**
- Windows x64 首要目标

`Packages/manifest.json` 已经固定依赖；打开工程时 Unity 会自动解析。

## 打开与运行

1. Unity Hub → Add project → 选择本目录 `unity/AIRoom.Unity`。
2. 首次打开或改了场景生成代码后，运行菜单 **AIRoom → Setup Toon Showcase**。
   它会重建 URP 资产、材质、灯光与 `Assets/AIRoom.Unity.Runtime/Scenes/ToonShowcase.unity`。
3. 打开 `Scenes/ToonShowcase.unity`，点 Play。
   - 右键拖拽：环绕
   - 滚轮：推拉
   - `1` / `2` / `3`：切换 Warm Studio / Night Window / Morning Soft

## 批处理

路径按本机 Unity 安装位置替换。

渲染一帧到 `Logs/airroom-showcase.png`：

```powershell
$unity = "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe"
$project = "<repo>\unity\AIRoom.Unity"

& $unity -projectPath $project `
  -executeMethod AIRoom.Unity.Editor.BuildShowcase.Capture `
  -quit -batchmode -logFile "$project\Logs\capture.log"
```

构建展示 Player 到 `Builds/Windows/AIRoomShowcase.exe`：

```powershell
& $unity -projectPath $project `
  -executeMethod AIRoom.Unity.Editor.BuildShowcase.BuildWindows `
  -quit -batchmode -nographics -logFile "$project\Logs\build-showcase.log"
```

构建 Shell 播放用的 Player 到 `Builds/Windows/AIRoomPlayer.exe`：

```powershell
& $unity -projectPath $project `
  -executeMethod AIRoom.Unity.Editor.BuildPlayer.BuildWindows `
  -quit -batchmode -nographics -logFile "$project\Logs\build-player.log"
```

Shell 从包的库条目启动这个 Player；Player 校验包、构建场景、连接独立的 Host 并轮询只读状态（ADR-0022）。

## 目录

| 路径 | 内容 |
| --- | --- |
| `Assets/AIRoom.Unity.Runtime/Runtime` | Look、轨道相机、运行时组件 |
| `Assets/AIRoom.Unity.Runtime/Runtime/Playback` | 包加载、glTFast 场景、机位、播放叠加层、Host 轮询 |
| `Assets/AIRoom.Unity.Runtime/Editor` | 场景生成、截图、Player 构建（不进 Player） |
| `Assets/AIRoom.Unity.Runtime/Shaders` | `AIRoom/Toon`：展示场景的 ramp 阴影、描边、硬高光、边缘光；`AIRoom/MToonURP`：VRM MToon 材质 |
| `Assets/AIRoom.Unity.Runtime/Resources/Looks` | 三套 Look JSON |
| `Assets/AIRoom.Unity.Runtime/Scenes` | `ToonShowcase.unity`、`Playback.unity` |
| `Assets/AIRoom.Unity.Runtime/Settings` | URP 资产与后处理 Profile |
| `Assets/AIRoom.Unity.Runtime/Materials` | 展示房间材质 |

`Library/`、`Logs/`、`Builds/`、`UserSettings/` 与 Unity 自动生成的 `.csproj` / `.sln` 已在 `.gitignore` 中排除。

## 已知限制

- 没有内置演示角色；运行时加载 VRM 0.x 或 VRM 1.0 角色并使用其自带的 MToon 材质（1.0 按 MToon10 参数映射到 `AIRoom/MToonURP`）。
- `AIRoom/Toon` 与 Look JSON 只用于展示场景；播放端的房间 PBR 与角色 MToon 均来自资产（ADR-0026）。
- 描边是反向外壳；硬法线立方体在棱角处会断边。MToon 的屏幕空间描边为投影空间近似。
- 监控墙最多 9 路同屏；房间机位超过 9 个时最后一格替换为当前活动机位。所有机位共享同一房间与角色实例，切换或开关监控墙不重新加载。
- 无观察者、最小化、遮挡、其他虚拟桌面或暂停时停止渲染已实现，1080p 实测记录在测试与发布说明中。
- Unity 内编辑模式 UI、真实设备音频混音与运行时导入 glTF/VRM 尚未完成。
