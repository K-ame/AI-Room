# 场景画风规格（`grade`，规范性文档）

实现：`src/AIRoom.Core/SceneModels.cs`（`SceneGrade` / `ScenePostGrade` / `SceneCharacterGrade`）、`unity/AIRoom.Unity/Assets/AIRoom.Unity.Runtime/Runtime/Playback/PostFxRig.cs`、`CharacterLook.cs`。场景结构见 `scene-composition.md` §2.5。

## 1. 边界

- `look` 负责房间导入材质的三渲二转换；`grade` 负责相机/成片与角色外观。两者互不依赖，可以单独出现。
- **没有 `grade` 时，播放器只应用摄影机制**：`environment.exposure`、ACES 色调映射、按机位切换的景深开关。Bloom、分离色调、暗角、颗粒、色差、镜头畸变与角色风格全部保持中性默认值。
- 有 `grade` 时只应用作者声明的字段；未声明的字段仍用下表中的默认值。
- 播放器不内置任何房间的成品数值。某个房间的夜景、冷暖、对比属于包数据，不属于产品。
- `grade` 是纯数据，不改变逻辑、行为、碰撞、相机位置或锚点。

## 2. 结构

```json
{
  "grade": {
    "post": { "bloom_intensity": 0.5, "black_lift": 0.0045 },
    "character": { "shade_cloth_color": "#9aa0c8", "shade_shift": 0.32 }
  }
}
```

`post` 与 `character` 都可单独缺省。颜色一律是 sRGB `#RRGGBB`。

## 3. `post` 字段

| 字段 | 类型 | 范围 | 不写时 | 含义 |
| --- | --- | --- | --- | --- |
| `bloom_intensity` | float | `[0, 4]` | `0` | 泛光强度；0 关闭 |
| `bloom_threshold` | float | `[0, 2]` | `0.9` | 进入泛光的亮度阈值 |
| `bloom_scatter` | float | `[0, 1]` | `0.7` | 泛光扩散半径 |
| `black_lift` | float | `[0, 0.2]` | `0` | 线性空间黑位抬升；`0.0045` 约等于 7% sRGB |
| `split_shadow_color` | color | — | 中性灰 | 分离色调的暗部乘色 |
| `split_highlight_color` | color | — | 中性灰 | 分离色调的高光乘色 |
| `split_balance` | float | `[-100, 100]` | `0` | 暗/高光分界偏移 |
| `white_temperature` | float | `[-100, 100]` | `0` | 白平衡色温 |
| `white_tint` | float | `[-100, 100]` | `0` | 白平衡色调 |
| `contrast` | float | `[-100, 100]` | `0` | 对比度 |
| `saturation` | float | `[-100, 100]` | `0` | 饱和度 |
| `color_filter` | color | — | 白 | 整体乘色（sRGB 上限 1，不表达超白） |
| `vignette_intensity` | float | `[0, 1]` | `0` | 暗角强度 |
| `vignette_smoothness` | float | `[0.01, 1]` | `0.2` | 暗角过渡 |
| `vignette_color` | color | — | 黑 | 暗角颜色 |
| `grain_intensity` | float | `[0, 1]` | `0` | 胶片颗粒强度 |
| `grain_response` | float | `[0, 1]` | `0.8` | 颗粒对亮度的响应 |
| `chromatic_aberration` | float | `[0, 1]` | `0` | 色差强度 |
| `lens_distortion` | float | `[0, 1]` | `0` | 广角/中景机位的桶形畸变；特写不应用 |
| `dof_aperture` | float | `[1, 32]` | 不写则关闭 | 人像机位的光圈；声明后才启用景深 |
| `dof_focal_length` | float | `[10, 300]` | `50` | 景深使用的焦距（mm） |

## 4. `character` 字段

`character` 出现即表示包作者选择由播放器统一塑造 MToon 角色。它只改材质参数，不改几何、骨骼或动画。

| 字段 | 类型 | 范围 | 不写时 | 含义 |
| --- | --- | --- | --- | --- |
| `shade_cloth_color` | color | — | 白 | 身体/衣物暗部乘色 |
| `shade_hair_color` | color | — | 白 | 头发暗部乘色 |
| `shade_face_color` | color | — | 白 | 脸部暗部乘色 |
| `face_tint` | color | — | 不乘 | 脸部贴图整体乘色 |
| `shade_toony` | float | `[0, 1]` | `0.9` | 身体/头发的色阶硬度 |
| `shade_shift` | float | `[-1, 1]` | `0.3` | 身体/头发的明暗分界 |
| `face_toony` | float | `[0, 1]` | `0.95` | 脸部色阶硬度（更宽，避免脏感） |
| `face_shift` | float | `[-1, 1]` | `0.35` | 脸部明暗分界 |
| `receive_shadows` | bool | — | `true` | 角色是否接收主光实时阴影。MToon 把阴影衰减乘进色阶输入，弹簧骨头发持续摆动时，投影边界会把明暗分界扫过脸部和领口；设为 `false` 后角色只按色阶与 SH 间接光造型 |
| `rim_color` | color | — | 不写则无 | 边缘光颜色 |
| `rim_power` | float | `[0.5, 16]` | `5` | 边缘光收窄 |
| `rim_lift` | float | `[0, 1]` | `0` | 边缘光基础抬升 |
| `outline_color` | color | — | 黑 | 描边颜色 |
| `outline_body_scale` | float | `[0, 0.05]` | `0` | 身体世界空间描边宽度（米）；0 关闭 |
| `outline_hair_scale` | float | `[0, 0.05]` | `0` | 头发世界空间描边宽度（米）；0 关闭 |

## 5. 与资产的关系

- legacy `VRM/UnlitTransparentZWrite` 导入造成的纯自发光材质是缺陷，播放器**无条件修复**：把贴图从 emission 移回 albedo，并转入 alpha-test 以写入深度（散景与 SSAO 需要）。修复只重置为平滑、无染色的色阶，不叠加任何风格。
- `character` 存在时，作者值覆盖资产的 MToon 参数。这是包作者对"这个房间里的角色如何被拍摄"的声明。
- 眼睛等贴花与皮肤共用图集，运行时不拆分；脸部色阶因此要求宽而软。

## 6. 规则

| 编号 | 规则 |
| --- | --- |
| R-GRADE-1 | `grade` 是纯数据，不改变世界状态、碰撞、相机或锚点 |
| R-GRADE-2 | 颜色必须是 `#RRGGBB`；数值越界记录 `grade_invalid`，播放时按默认值处理，不阻止播放 |
| R-GRADE-3 | 没有 `grade` 时，画面不得包含任何房间专属的后期或角色风格 |
| R-GRADE-4 | 同一场景、灯光与 `grade` 必须得到相同画面；仅允许抗锯齿与时间相关效果造成像素级差异 |
| R-GRADE-5 | `character` 只写 MToon 材质参数，不改网格、骨骼、动画或材质贴图 |
| R-GRADE-6 | 景深只在作者声明 `dof_aperture` 后启用；镜头畸变只作用于广角/中景机位 |

## 7. 非目标

- 由 `grade` 提供 LUT 文件或自定义 shader。
- 逐机位的画风差异（一个场景一套 `post`；机位只决定构图与景深开关）。
- 用 `grade` 改变灯光、曝光、材质基色或几何。
