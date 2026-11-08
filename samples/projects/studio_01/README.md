# studio_01 — 场景组合参考示例

一个 4 m × 4 m 的小工作室，演示 `airoom.room/0.2` 与 `airoom.scene/0.1` 的配套写法。

- `room.airoom.json`：语义层。zone、object、anchor、affordance、cameras，`object.node` / 机位 `node` 指向场景实例 id。
- `scene.airoom.json`：可见层。35 个实例（家具、书、杯子、灯、相框等小物件）、4 盏非环境灯 + 1 盏环境灯，含父子变换与材质覆盖。
- `assets/studio_kit.gltf`：**占位资产**，只有节点树、没有几何体。替换为真实模型时保留节点名即可，
  或同步修改场景里的 `node` 路径。

要点：

- `desk_main` 是桌面小物件的父实例；子实例坐标相对父实例。
- 书架上的 7 本书共用同一个 `assets/studio_kit.gltf`，靠 `node` 与 `material_overrides` 区分。
- `cup_01` 的可见形态由 `room` 的 `state_visuals` 决定；当前状态为 `half`。
- `cam_rig` 只是机位的可视参照；主镜头 `cam_main` 由 `room.cameras` 的 `node` 引用它，另一台 `cam_desk` 只给出 `pos` / `look_at`，不依赖场景节点。
- 纯装饰实例（如 `tray_01`、`picture_01`）没有 object 引用，是合法的。

校验：

```bash
dotnet run --project tests/AIRoom.Tests -c Release -- --filter SC-08
```
