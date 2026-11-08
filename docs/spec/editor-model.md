# 编辑模型规格（v0.2，规范性文档）

可执行规格：`tests/AIRoom.Tests` 中的 `E-*` 测试。实现：`src/AIRoom.Editing`。
编辑模式是应用的**运行时功能**（ADR-0008），所以编辑逻辑必须与引擎无关：不引用 UnityEngine / UnityEditor，不做 IO，不做序列化（经 `IJsonCodec` 与 Host/Unity 侧的序列化库对接）。编辑 UI（选择、拖拽、手柄）属于 Unity 层，不在本文范围。

## 1. 房间文档（RoomDocument）

`RoomDocument` 包住一个 `RoomDefinition`，是编辑 UI 唯一允许修改房间数据的入口。

- **R-DOC-1** 一切修改都通过 `Execute(IEditCommand)`；UI 不得直接改 `Room` 的字段。
- **R-DOC-2** `Undo()`/`Redo()` 严格互逆：任意命令序列执行后全部撤销，`Room` 必须与初始逐字段相同（用 `RoomCanonicalizer.Normalize` 比较）；撤销后再重做同样如此。
- **R-DOC-3** 命令失败（前置条件不满足）抛 `EditException`，**不得改变文档**，也不进入撤销栈。
- **R-DOC-4** `IsDirty`：执行/撤销/重做后为 true，`MarkSaved()` 后为 false；撤销回到保存点时为 false。
- **R-DOC-5** `Changed` 事件在每次执行、撤销、重做之后触发恰好一次。
- **R-DOC-6** `Validate()` 返回 `RoomValidator` 的结果；文档**允许**处于无效状态（编辑中途），但导出前必须无问题。
- **R-DOC-7** `Snapshot()` 返回 `Room` 的深拷贝，之后对文档的修改不影响它。

## 2. 命令

`IEditCommand { string Name; void Apply(RoomDefinition room); void Revert(RoomDefinition room); }`
`Apply` 在前置条件不满足时抛 `EditException`，且在抛出前不得修改 `room`。

必须提供的命令（位于 `AIRoom.Editing.Commands`）：

| 命令 | 行为与前置条件 |
| --- | --- |
| `AddZone(ZoneDef)` | id 必须唯一 |
| `RemoveZone(id)` | 没有物件引用该 zone（`start.zone` 也算引用） |
| `AddObject(ObjectDef)` | id 唯一；若指定了 zone 它必须存在 |
| `RemoveObject(id)` | 没有其他物件的 affordance 通过 `obj/anchor` 引用它的锚点；`start.anchor`、锚点 `facing.object` 与任一机位的 `approach_anchor.facing.object` 也不得引用它 |
| `RenameId(kind, oldId, newId)` | `kind` 为 `Zone` 或 `Object`；`newId` 唯一且非空（object id 也不得与机位 id 冲突）。**必须同步改写所有引用**：物件的 `zone`、`start.zone`、`start.anchor`（`obj/anchor`）、affordance 的跨物件 `anchor`、锚点 `facing.object` 与所有机位 `approach_anchor.facing.object` |
| `SetObjectZone(objectId, zoneId)` | zone 存在 |
| `AddAnchor(objectId, AnchorDef)` / `RemoveAnchor(objectId, anchorId)` | id 唯一；移除时不得被 affordance 或 `start.anchor` 引用 |
| `MoveAnchor(objectId, anchorId, float[3] pos)` | 锚点存在 |
| `SetAnchor(objectId, AnchorDef)` | 按 id 原地替换锚点；id 存在且不变；`pose` 必须是 sit/lie/stand/touch/lean；`pos` 为 3 个数或省略；`facing` 只能给 `object` 或 `yaw` 之一，`yaw` 在 `[0, 360)`，`object` 必须存在 |
| `SetAffordance(objectId, AffordanceDef)` / `RemoveAffordance(objectId, verb)` | verb 在该物件上唯一；引用的锚点必须存在；`sets` 的键值必须在 `states` 允许范围内 |
| `SetStateDefinition(objectId, key, values)` / `SetInitialState(objectId, key, value)` | 值必须在允许范围内；移除某个值时不得被 `state` 或 `sets` 使用 |
| `SetCamera(CameraDef)` | 按 id 新增或替换机位。id 非空且不得与 zone/object id 冲突；必须有 `pos`+`look_at`（成对、各 3 个数）或 `node`；`fov_deg` 在 `[10, 120]`；`facing` 只能给 `object` 或 `yaw` 之一。设为 `primary: true` 时清除其他机位的 primary |
| `RemoveCamera()` / `RemoveCamera(id)` | 无参数时移除主镜头；带参数时按 id 移除。列表中的其他机位顺序不变 |
| `SetPerformance(PerformanceDef)` / `RemovePerformance(id)` | `SetPerformance` 按 id 新增或原地替换；`match.verb` 非空；`match.object`、`match.anchor` 与 `props[].object` 必须存在（`observer`/`camera` 仅 look/approach_camera 表演可引用）。`RemovePerformance` 的 id 必须存在 |
| `SetCameraRole(cameraId, role)` | 机位必须存在；`role` 为 wide/medium/closeup/insert 之一，空值表示清除 |
| `AddCue(CueDef)` / `SetCue(CueDef)` | `AddCue` 要求 id 唯一并追加；`SetCue` 按 id 原地替换、保持声明顺序（同优先级 cue 的顺序决定命中）。两者都要求 `camera` 必填且存在，`on` 为四种事件之一 |
| `RemoveCue(id)` | id 必须存在；列表中的其他 cue 顺序不变 |
| `SetStart(StartDef)` | 引用必须存在 |

每个命令的 `Revert` 必须精确还原 `Apply` 之前的状态（包括列表中的位置）。

## 3. 规范化与稳定序列化

`RoomCanonicalizer.Normalize(RoomDefinition)` 返回深拷贝，并保证：

- 所有 `Dictionary` 的条目按键的 ordinal 顺序重新插入（序列化后的键序稳定）。
- 所有 `List` 保持原有顺序（顺序在语义上有意义：定义顺序决定 `observe` 里的排序）。
- 空集合保持为空集合，null 保持为 null。

项目文件的序列化约定（由 `AirJson.Indented` 负责）：snake_case、两个空格缩进、LF、末尾换行、省略 null。**相同的逻辑内容必须序列化成逐字节相同的文本**，这样 Git 里的差异干净。
`RoomCanonicalizer.AreEqual(a, b)` 比较两个房间在规范化后是否逐字段相同（供往返测试用）。

## 4. 迁移

`IRoomMigration { string FromSchema; string ToSchema; string Migrate(string json); }` 在 JSON 文本层面工作（旧版本可能无法反序列化成当前 DTO）。
`RoomMigrator.Migrate(json)`：读取 `schema`，按已注册的迁移链升到当前版本；已是当前版本则原样返回；`schema` 缺失、未知或高于当前版本 → 抛 `EditException`（原因 `unsupported_schema`）。编辑模式在打开旧项目时自动迁移并先备份原文件。

已实施的 `airoom.room/0.1 → 0.2`（ADR-0009）：

- 顶层 `camera` 对象变成 `cameras` 数组的唯一条目，未写 `primary` 时补 `primary: true`；`camera` 为 null 时直接移除。
- 顶层同时出现非 null 的 `camera` 与 `cameras` → 迁移失败（`unsupported_schema`），由作者决定保留哪一台。
- 锚点与机位走近点的 `facing` 字符串 `"<objectId>"` 变成 `{"object": "<objectId>"}`；已经是对象形式的不动。
- 其他字段（包括未知字段）原样保留；已经是 0.2 的文本逐字节返回。迁移是幂等的。往返测试用 `RoomCanonicalizer.AreEqual` 与手写 0.2 文档做规范化比较。

## 5. 推断接口（创作者辅助）

```
SceneNodeInfo   { Id, Name, Path, ParentPath, float[] Center [x,y,z], float[] Size [w,h,d] }   // 由引擎侧从场景构造
InferenceSuggestion { ObjectId, Type, Label, List<AnchorDef> Anchors, List<AffordanceDef> Affordances, double Confidence (0..1), string Reason }
IInferenceProvider  { string Name; List<InferenceSuggestion> Infer(IReadOnlyList<SceneNodeInfo> nodes); }
```

- **R-INF-1** 推断只产生**建议**，永不自动应用；编辑 UI 让创作者确认后，通过 `AddObject`/`SetAffordance` 等命令写入，并标记 `inferred = true`、确认后 `confirmed = true`。
- **R-INF-2** 提供者不得修改输入，且对相同输入输出相同（确定性）。
- **R-INF-3** 每条建议必须带 `Confidence` 与可读的 `Reason`。
- **R-INF-4** 默认提供者 `RuleBasedInferenceProvider`（零依赖，按节点名称关键词与包围盒推断）。建议的 `ObjectId` 取节点的 `Id`（引擎保证唯一），`Label` 取节点的 `Name`。锚点 id 约定：`sit` 为 `seat`，`lie` 为 `lie`，站立类（`read`、`look_out`、`play`）为 `front`；affordance 的 `Anchor` 引用这些本地 id。
  `top` 指包围盒顶面高度（`center.y + size.h / 2`），`cx`、`cz` 指包围盒中心，`d` 指 `size.d`。关键词不区分大小写：

| 名称含 | `Type` | verbs（锚点） |
| --- | --- | --- |
| `chair` `椅` | chair | `sit`（sit 锚点 `[cx, min(top, 0.5), cz]`） |
| `sofa` `沙发` | sofa | `sit`（sit 锚点）、`lie`（lie 锚点，位于 sit 锚点的 +z 方向 0.4 m） |
| `bed` `床` | bed | `lie`（lie 锚点 `[cx, top, cz]`）、`sit` |
| `desk` `table` `桌` | desk | 无锚点；`use` 引用最近的 chair 的 sit 锚点（若没有则不产生 affordance） |
| `bookshelf` `shelf` `书架` | bookshelf | `read`（stand 锚点 `[cx, 0, cz + d/2 + 0.6]`，朝向该物件） |
| `window` `窗` | window | `look_out`（stand 锚点同上） |
| `piano` `keyboard` `琴` | keyboard_instrument | `play`（stand 锚点同上） |
| `cup` `mug` `杯` | cup | `drink`（引用最近 chair 的 sit 锚点；状态 `fill: empty/half/full`） |

- 这些关键词与偏移量是**初值**，可在实现中调整，但必须保持 R-INF-1~3，并在 `CHANGELOG.md` 记录变化。
- 可选的视觉模型提供者是另一个 `IInferenceProvider` 实现，不在 v0.1 范围内。

## 6. 导入与导出流程（编辑模式）

- **导入房间场景**：引擎侧加载 glTF/GLB（运行时导入）→ 构造 `SceneNodeInfo` → 推断建议 → 创作者确认 → 写入项目。
- **导入角色**：加载 VRM → 读取授权元数据（`package-format.md` §7）→ 生成 `body.airoom.json` 草稿（骨骼映射、可用表情）→ 创作者确认。
- **导出包**：`RoomDocument.Validate()` 无问题 → 补全并校验 manifest → `PackageBuilder` 生成包（`package-format.md` §3）→ 用 `PackageValidator`（`ForDistribution = true`）再校验一遍，通过才算导出成功。导出失败不得留下半个文件。
- **保存项目**：写入时先写临时文件再替换；永不覆盖未迁移备份。

## 7. v0.2 场景与表演扩展（目标）

ADR-0016 与 ADR-0017 引入场景文档与表演数据。编辑模型相应扩展，规则不变：

- **`SceneDocument`**：包住 `SceneDefinition`，提供与 `RoomDocument` 相同的 `Execute` / `Undo` / `Redo` / `IsDirty` / `Changed` / `Snapshot`，以及 `ValidateScene()`。命令实现 `ISceneCommand`，命令表见 `scene-composition.md` §3。R-DOC-1~7 全部适用。
- **`ProjectDocument`**：编辑器唯一入口，直接持有 `RoomDefinition` 与 `SceneDefinition`（以及可选可用资产列表），并把房间命令、场景命令与跨文档命令适配到**一个**撤销栈。跨文档命令（例如 `AddObjectWithInstance`）必须原子：要么两个文档都改变，要么都不改变。撤销同样原子。
- **跨文档一致性**：`ProjectDocument.Validate()` 返回 `ProjectValidation`：`RoomProblems`（含 `performances[]` / `cues[]` 的 R-PF 错误）、`RoomWarnings`（R-PF-8 的可达性警告等）与 `SceneIssues`（含 `object.node`、机位 `node`、cue 目标的引用问题）。`HasErrors` 阻止导出；`HasWarnings` 只要求作者确认，不阻止导出。
- **预览不写数据**：编辑器预览走 `AIRoom.Presentation` 的导演与选择器，与播放端同一套规则；预览状态不进入撤销栈，也不改变文档。
- **保存与往返**：房间、场景与 manifest 一起保存；序列化逐字节稳定；撤销回保存点时 `IsDirty` 为 false。

`RoomDocument` 仍然可以单独使用（headless 测试、包校验）；`ProjectDocument` 是编辑器 UI 使用的门面。
