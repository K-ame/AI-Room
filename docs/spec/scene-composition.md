# 场景组合规格（v0.2 目标，规范性文档）

依据：ADR-0017。实现：`AIRoom.Core` 的场景 DTO 与 `SceneValidator`（`AIRoom.Packaging` 也要用，故放在 Core）、`AIRoom.Editing` 的场景命令与文档，Unity 编辑器 UI。
本文定义项目内场景文档的形状与规则。运行时只读导出后的包，不读编辑期文档。

## 1. 文件与职责

- 项目文件夹包含 `scene.airoom.json`、`room.airoom.json` 与资产目录（glTF/GLB、贴图、音频）。
- `scene.airoom.json` 描述**看得见的东西**：实例、变换、材质覆盖、灯光、环境。
- `room.airoom.json` 描述**语义**：zone、object、anchor、affordance、state、cameras、performances、cues。
- 两者通过 id 关联：`object.node` 引用场景实例 `id`。语义层可以有多个 object 指向同一实例（例如同一书架上不同层的书），场景层可以有纯装饰实例。
- 文档是纯数据，不含脚本、路径穿越或外部 URL。
- **首要消费者是编辑器**：作者在视口里摆放、旋转、缩放、复制物件，调材质与灯光，并实时预览；场景文档是这些操作的唯一权威。

## 2. 场景文档

```json
{
  "schema": "airoom.scene/0.1",
  "environment": {
    "ambient_color": "#20242e",
    "ambient_intensity": 0.35,
    "sky": "",
    "fog": { "color": "#0b0d12", "density": 0.02 },
    "exposure": 1.0
  },
  "instances": [
    {
      "id": "chair_main",
      "asset": "assets/furniture.glb",
      "node": "Chair/Swivel",
      "parent": "room_root",
      "pos": [0.0, 0.0, -0.4],
      "rot_euler_deg": [0.0, 15.0, 0.0],
      "scale": [1.0, 1.0, 1.0],
      "visible": true,
      "material_overrides": [
        { "node": "Fabric", "base_color": "#2b2f3a", "roughness": 0.85 }
      ]
    }
  ],
  "lights": [
    {
      "id": "desk_lamp",
      "type": "spot",
      "pos": [0.8, 1.4, -0.2],
      "rot_euler_deg": [60.0, -20.0, 0.0],
      "color_srgb": "#ffb46b",
      "intensity": 2.2,
      "range_m": 4.0,
      "spot_angle_deg": 55.0,
      "shadows": true
    }
  ]
}
```

### 2.1 字段规则

- `schema`：必须是 `airoom.scene/0.1`。
- `id`：文档内唯一，非空，只允许字母、数字、`_`、`-`。
- `asset`：包内相对路径，必须存在且扩展名为 `.glb` / `.gltf`；禁止绝对路径、`..`、UNC 与 URL。
- `node`：glTF 内节点路径；允许为空，表示资产根节点。
- `parent`：另一个实例 `id` 或空；不得形成环；根实例 `parent` 为空。
- `pos` / `scale`：三个数，米；`scale` 每轴必须大于 0。
- `rot_euler_deg`：三个数，度，按 Y-X-Z 顺序应用；与 ADR-0009 的左手系一致。
- `visible`：缺省 `true`。隐藏实例仍参与语义引用，但导出时必须由作者确认。
- `role`：可选，作者给模型赋予的语义角色：`room_shell`（房间壳）、`floor`（地板）或留空。引擎不默认生成壳或地板，也不要求场景里存在它们；同一角色可以赋给多个实例（壳通常由多块墙组成）。
- `material_overrides[]`：按 glTF 节点或材质名覆盖；字段为 `base_color`、`emissive_color`、`emissive_intensity`、`roughness`、`metallic`。`base_color` 与 `emissive_color` 是 sRGB `#RRGGBB`，写入材质前转换到线性空间，与灯光和环境色一致。

### 2.2 灯光

- `type`：`ambient`、`directional`、`point`、`spot`。
- `ambient` 只允许一盏，使用 `color_srgb` 与 `intensity`；存在时覆盖 `environment.ambient_color` / `ambient_intensity`。
- 非环境灯必须有 `pos`；`directional` / `spot` 必须有 `rot_euler_deg` 或 `look_at`（二选一）。
- `intensity >= 0`；`range_m > 0`（`directional` 除外）；`spot_angle_deg` 在 `[1, 179]`。
- 单个房间最多 **32** 盏非环境灯；超过由校验器拒绝。
- 不承诺实时全局光照；屏幕亮光用 emissive + point 近似。

### 2.3 环境

- `sky` 为空时使用 `ambient_color` 纯色背景；不为空时必须是包内 `.png` / `.jpg` / `.jpeg` / `.webp` 文件且实际存在。
- `fog.density` 在 `[0, 1]`；`exposure` 在 `[0.1, 8]`。
- 环境不随观察者移动；不允许 HDR 全景外部下载。

### 2.4 外观（`look`）

- 可选的顶层 `look` 块把房间导入材质切换为 `AIRoom/Toon`；字段、默认值与校验规则见 `look-profiles.md` §2.1。
- 缺省（没有 `look`）时房间保持 glTF PBR，行为与 `airoom.scene/0.1` 旧文档一致。
- `look` 只描述材质着色与底色补光，不包含灯光、曝光、后处理或相机；灯光与曝光仍由 `lights` / `environment` 决定，相机与角色外观由 `grade` 决定。
- 非法字段记录 `look_invalid` 并按默认值回退，不阻止播放。

### 2.5 画风（`grade`）

- 可选的顶层 `grade` 块描述成片与角色的画风，字段与取值范围见 `scene-grade.md`。
- `grade.post` 是给播放器的后处理配方（bloom、黑白位、分离色调、暗角、颗粒、镜头畸变、景深）；`grade.character` 是 MToon 角色的赛璐珞参数（色阶、边缘光、描边）。
- 两者都是可选的：没有 `grade` 时播放器使用管线中性默认值，不包含任何房间专属风格。
- `grade` 与 `look` 相互独立：只想调色、不想转换房间材质时，可以只写 `grade`。
- 非法字段记录 `grade_invalid` 并按默认值回退，不阻止播放。

## 3. 编辑命令

新增命令（`AIRoom.Editing.Commands`），全部实现场景专用接口 `ISceneCommand`（`Apply` / `Revert` 接收 `SceneContext`，包含场景、房间与可用资产），遵守 `editor-model.md` 的 R-DOC-1~7。房间命令仍是 `IEditCommand`；两者由 `ProjectDocument` 适配到同一撤销栈，跨文档命令实现 `IProjectCommand`。

| 命令 | 前置条件 |
| --- | --- |
| `AddInstance(SceneInstance)` | id 唯一；`asset` 存在；`parent` 存在或为空；不得成环 |
| `RemoveInstance(id)` | 没有其他实例以它为 parent；没有 object、机位或 cue 引用它 |
| `SetTransform(id, pos, rot, scale)` | 实例存在；`scale > 0` |
| `SetVisible(id, visible)` | 实例存在 |
| `SetInstanceRole(id, role)` | 实例存在；`role` 为空或 `room_shell` / `floor` |
| `SetObjectNode(objectId, nodeId)` | 物件存在；`nodeId` 为空或引用存在的实例 |
| `Reparent(id, parentId)` | 两者存在；不得成环 |
| `SetMaterialOverride(id, overrides)` | 实例存在；字段在允许范围内 |
| `AddLight(LightDef)` | id 唯一；非环境灯不超过 32；字段合法 |
| `SetLight(LightDef)` | 灯存在；字段合法 |
| `RemoveLight(id)` | 灯存在 |
| `SetEnvironment(EnvironmentDef)` | 字段合法 |

`Revert` 必须精确还原，包括实例与灯光的声明顺序。
新增、删除与变换只改场景文档，不改 `room.airoom.json`；跨文档的一致性由 `ValidateScene()` 检查。
需要同时写入房间与场景时用 `ProjectDocument` 与 `AddObjectWithInstance`：先检查两侧前置条件，再原子写入，一次撤销同时还原两份文档。

## 4. 语义与场景的一致性

- 每个 `object.node` 必须引用存在的实例 `id`。缺失 → 错误 `missing_scene_instance`。
- 机位的 `node` 若给出，同样引用实例；机位不要求可见实例，但必须由 `pos` + `look_at`（成对）或 `node` 至少一种方式定义视角。`node` 引用的实例存在时按其变换放置镜头，否则按 `pos` / `look_at` 放置。
- 同一实例可以被多个 object 引用；不要求一对一。
- 场景中的纯装饰实例允许存在，但导出前给出“未被语义引用”的提示，不阻止导出。
- `visible = false` 的实例被 object 引用时给出警告；导出前必须确认。

## 5. 导出

- 导出时把场景文档与资产烘焙为运行时场景；包内不保留绝对路径、编辑器临时文件或未引用资产。
- 实例、灯光按 `id` 排序写出；浮点统一格式（最多 6 位小数，去掉尾随零）。
- 相同内容导出必须逐字节相同；往返测试用规范化比较。
- 导出失败不得留下半个包（`editor-model.md` §6）。
- 运行时只读烘焙结果；Host 与 MCP 不加载场景。

## 6. 校验清单

| 编号 | 规则 |
| --- | --- |
| R-SC-1 | `schema` 受支持；`id` 唯一且字符合法 |
| R-SC-2 | `asset` 是包内相对路径且存在；禁止绝对路径、`..`、UNC、URL |
| R-SC-3 | `parent` 存在且无环；`scale > 0`；`rot_euler_deg` 为三个有限数 |
| R-SC-3a | `role` 为空、`room_shell` 或 `floor` |
| R-SC-4 | 非环境灯不超过 32；字段范围合法；`ambient` 最多一盏 |
| R-SC-5 | `object.node` / 机位 `node` 引用的实例存在 |
| R-SC-6 | 材质覆盖字段与取值合法 |
| R-SC-7 | 场景文档不含脚本、外部 URL 或可执行内容 |
| R-SC-8 | 导出逐字节稳定；相同输入得到相同输出 |
| R-SC-9 | `look` 字段名、颜色与数值范围合法；非法项记录 `look_invalid`，不阻止播放 |
| R-SC-10 | `grade` 字段名、颜色与数值范围合法；非法项记录 `grade_invalid`，不阻止播放 |

## 7. 编辑工作流

编辑器必须让作者在不手写 JSON 的情况下完成整个房间：

1. **导入资产**：拖入 glTF / GLB；选择要导入的节点；重复导入同一资产时复用实例，不复制文件。
2. **摆放**：视口手柄移动、旋转、缩放；网格与角度吸附；复制、成组、隐藏；所有操作可撤销。
3. **调材质**：按节点或材质覆盖颜色、发光、粗糙度、金属度；显示原始 glTF 值与覆盖值的差异，可一键还原。
4. **打光**：放置点光/聚光/平行光，拖动位置与方向，实时预览；显示灯光数量与预算；环境光、雾、曝光在环境面板调整。
5. **绑定语义**：把场景实例绑定到 object；在视口里放置锚点并编辑朝向；未绑定实例以不同颜色标出。密集房间应支持框选批量绑定与基于包围盒的建议（`RoomDocument` 的推断接口）。作者建好的墙体、地板分别标记为 `room_shell` / `floor`，引擎不代替作者生成。
6. **组合检查**：视口内切换主镜头与各机位预览；密度、遮挡、穿模、悬空物件用可视化提示标出。
7. **导出**：校验通过后导出包；导出前显示未被语义引用的实例、隐藏但被引用的实例、超预算灯光等清单。

编辑器自己的自由观察相机不属于场景文档，不写入导出结果；只有显式“添加为机位”才写入 `cameras[]`（ADR-0009）。

### 7.1 从 v0.1 房间迁移

v0.1 的 `object.node` 是 glTF 节点路径（如 `Props/DeskChair`），v0.2 是场景实例 `id`，两者语义不同。迁移**不做路径猜测**：

1. 迁移器只把房间升到 `airoom.room/0.2`，转换机位与朝向字段，不生成场景实例，不清空 `object.node`。
2. 编辑器加载旧房间时，把无法解析的 `object.node` 列进“待绑定”清单；这些物件在语义面板标为未绑定，导出被阻止。
3. 作者导入对应 glTF，创建场景实例（§7 第 1~2 步），用 `SetObjectNode` 把物件绑定到实例。
4. 绑定完成后 `object.node` 是实例 `id`，校验通过，导出解除阻止。

迁移器永远不把斜杠路径当成实例 `id`，也不根据名字相似度自动配对。迁移与绑定都留在编辑器里完成，包格式与运行时不受影响。

## 8. 非目标

- 地形、大型户外、开放世界流式加载。
- 实时全局光照、光线追踪、体积雾的高级效果。
- 程序化摆放、物理模拟、破坏系统。
- 在 Host 或 MCP 中加载或编辑场景。
