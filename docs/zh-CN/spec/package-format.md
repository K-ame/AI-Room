# 项目与包格式规格（v0.1，规范性文档）

可执行规格：`tests/AIRoom.Tests` 中的 `P-*` 测试。实现：`src/AIRoom.Packaging`。
**包是不受信任的输入。** 任何来自包的路径、大小、类型、内容，在使用前都必须先通过 `PackageValidator`。

## 1. 术语

| 概念 | 含义 |
| --- | --- |
| 项目（Project） | 磁盘上的可编辑文件夹，编辑模式读写它。文本为主，便于 Git |
| 包（Package） | 由项目导出的、不可变的分发单元：一个扩展名为 `.airoom` 的 zip；其解包后的文件夹叫“包文件夹” |
| 库（Library） | 已安装包的目录（见 §9） |

## 2. 文件布局（项目与包相同，项目多一个编辑器目录）

```
manifest.airoom.json     必需
room.airoom.json         kind 为 room 或 bundle 时必需
body.airoom.json         kind 为 body 或 bundle 时必需（角色能力声明，可后续版本再细化）
scene.airoom.json        v0.2 目标：kind 为 room 或 bundle 时必需；场景组合见 spec/scene-composition.md
clips.airoom.json        可选，导出时生成的运行时 clip 映射（schema airoom.clips/1）；项目里不存在，编辑器库在 .airoom-editor/，见 ADR-0024
assets/...               glTF/GLB、VRM、纹理、图标等
assets/audio/...         音频（.ogg / .wav），规则见 spec/audio.md
preview.png              可选，缩略图，≤ 1 MiB；Home/库的封面
settings.airoom.json     可选，作者声明的功能与设置，规则见 spec/settings.md
LICENSE*  CREDITS.md     可选，文本
.airoom-editor/          仅项目有：撤销历史、缓存、编辑器设置。导出时不得包含
```

## 3. 容器

- 包是 zip。条目名为 UTF-8，路径分隔符只能是 `/`；不得加密；压缩方式只允许 store 或 deflate。
- 导出时：条目按路径的 ordinal 顺序写入；时间戳固定为 2000-01-01 00:00:00；这样相同内容得到逐字节相同的包（可复现，便于哈希与审核）。

## 4. manifest.airoom.json

```json
{
  "schema": "airoom.package/0.1",
  "id": "studio-01",
  "version": "1.0.0",
  "kind": "room",
  "title": "小工作室",
  "description": "",
  "author": { "name": "someone", "url": "" },
  "license": { "id": "CC-BY-4.0", "url": "" },
  "rating": "everyone",
  "tags": ["cozy", "night"],
  "requires": { "airoom": ">=0.1.0", "schemas": ["airoom.room/0.1"] },
  "entry": { "room": "room.airoom.json" },
  "files": [ { "path": "room.airoom.json", "sha256": "…", "size": 1234 } ],
  "models": [],
  "created": "2026-11-04T10:00:00Z",
  "generator": "airoom-editor/0.1.0"
}
```

| 字段 | 规则 |
| --- | --- |
| `schema` | 必须是 `airoom.package/` 开头且主版本受支持（v0.1 只支持 `airoom.package/0.1`） |
| `id` | 小写字母、数字、`.`、`_`、`-`，1–64 个字符，不以符号开头或结尾 |
| `version` | 语义化版本 `MAJOR.MINOR.PATCH`（可带预发布后缀） |
| `kind` | `room`、`body` 或 `bundle` |
| `title` | 必填，1–80 个字符 |
| `license` | 必填：`id`（SPDX 标识或 `custom`）；`custom` 时 `url` 必填 |
| `rating` | 必填。v0.1 官方构建只接受 `everyone`（ADR 与 README 的“全年龄”立场）；字段保留以便将来扩展 |
| `requires.airoom` | 最低兼容版本；`requires.schemas` 里的每个房间 schema 版本必须受支持 |
| `entry` | 指向包内文件；kind 要求的入口必须存在 |
| `files` | 除 `manifest.airoom.json` 自身外，**包内每个文件**都必须列出，含 `sha256`（小写十六进制）和 `size` |
| `models` | 每个 VRM 模型一项，记录其授权元数据（§7） |
| 未知字段 | 读入时忽略（向前兼容） |

v0.2 目标的 `room` / `bundle` 包还必须在 `requires.schemas` 中列出 `airoom.scene/0.1`。

`settings.airoom.json` 不是 manifest 字段，而是包内的可选内容文件；它不改变 `entry` 或 `files` 的规则。包含该文件的包可以在 `requires.schemas` 中列出 `airoom.settings/0.1` 以要求支持设置的应用；不列出时，不支持该文件的旧版本会忽略它。`preview.png` 同时作为 Home/库的封面；缺失时由应用生成占位图，不引入包外路径。

## 5. 文件类型

- **允许**（按扩展名，不区分大小写）：`.json`、`.png`、`.jpg`、`.jpeg`、`.webp`、`.gltf`、`.glb`、`.bin`、`.vrm`、`.txt`、`.md`、`.ogg`、`.wav`。
- **明确禁止**（原因码 `forbidden_type`）：可执行或脚本类，包括 `.exe .dll .so .dylib .bat .cmd .sh .ps1 .py .js .ts .lua .cs .jar .msi .com .scr` 与 Unity 专有的 `.unity3d .assetbundle .unitypackage .asset .prefab .unity`。
- **嵌套压缩包**（`.zip .7z .rar .tar .gz .airoom`）：`nested_archive`。
- 其余未知扩展名：`unknown_type`。
- `.bin` 只能被同包内某个 `.gltf` 引用。
- `.ogg` 必须是 Vorbis，`.wav` 必须是未压缩 PCM；单文件 ≤ 20 MiB，单包音频总量 ≤ 256 MiB，采样率 44.1 kHz 或 48 kHz。`PackageValidator` 只按扩展名与大小校验，编解码细节由导入/播放端检查（`spec/audio.md`）。

## 6. 校验规则（`PackageValidator`）

`PackageValidator.Validate(source, options)` 返回 `PackageIssue` 列表（`Code`、`Path`、`Message`），**空列表才算通过**；它必须在不解压到磁盘的前提下完成，且遇到任何问题都不得抛异常。

默认限制 `PackageLimits`：包文件 ≤ 512 MiB；解压后总大小 ≤ 1 GiB；单文件 ≤ 256 MiB；文件数 ≤ 5000；压缩比（解压后/压缩后）≤ 100；路径长度 ≤ 200；JSON 文件 ≤ 5 MiB；预览图 ≤ 1 MiB。

| 编号 | 规则 | 原因码 |
| --- | --- | --- |
| R-PKG-0 | 包本身必须能作为 zip 读取（不是损坏、被截断或根本不是 zip）。这条由 `ZipPackageSource`/`PackageReader` 在打开时报告，`PackageValidator` 不会看到无法读取的包 | `package_unreadable` |
| R-PKG-1 | 必须有 `manifest.airoom.json`；它必须是合法 JSON 且能解析为 `PackageManifest`；大小不得超过 `MaxJsonBytes` | `manifest_missing` / `manifest_invalid` / `too_large` |
| R-PKG-2 | 路径必须安全：不含 `..` 段、不以 `/` 开头、不含 `\`、不含盘符、不含空段（`a//b`）、不含控制字符、不超长。**包括目录条目** | `unsafe_path` |
| R-PKG-3 | 不允许符号链接 | `symlink` |
| R-PKG-4 | 路径不得重复（按 ordinal 与不区分大小写两种比较都不得重复） | `duplicate_path` |
| R-PKG-5 | 文件类型规则见 §5 | `forbidden_type` / `nested_archive` / `unknown_type` |
| R-PKG-6 | 大小与数量限制见上；任一超出 | `too_large` / `too_many_files` |
| R-PKG-7 | 任一文件的压缩比超过限制 | `zip_bomb` |
| R-PKG-8 | `files` 必须与实际文件逐一对应：缺失、多出、哈希不符或大小不符 | `file_missing` / `file_not_listed` / `hash_mismatch` / `size_mismatch` |
| R-PKG-9 | `schema` 受支持；`requires.schemas` 受支持 | `unsupported_schema` |
| R-PKG-10 | `id`、`version`、`kind`、`title`、`license`、`rating` 符合 §4 | `id_invalid` / `version_invalid` / `kind_invalid` / `title_invalid` / `license_missing` / `rating_not_allowed` |
| R-PKG-11 | `entry` 指向的文件必须存在；房间入口必须能解析，并通过 `RoomValidator`（每个问题一条 `room_invalid`，`Message` 带该问题文本） | `entry_missing` / `room_invalid` |
| R-PKG-12 | 当 `options.ForDistribution` 为 true：`models` 中任一项 `allow_redistribution` 不为 true → `redistribution_forbidden`；`models` 里每一项必须对应包内一个 `.vrm` | `redistribution_forbidden` / `model_not_listed` |
| R-PKG-13 | 项目的 `.airoom-editor/` 不得出现在包里 | `editor_data_in_package` |
| R-PKG-14 | 音频文件单文件 ≤ 20 MiB，单包音频总量 ≤ 256 MiB | `too_large` |
| R-PKG-15（v0.2 目标） | `requires.schemas` 声明 `airoom.scene/0.1` 或 `airoom.room/0.2` 的 `room` / `bundle` 包必须包含 `scene.airoom.json`；该文件只要存在就必须能解析并通过 `SceneValidator`，其中引用的模型资产必须实际存在于包内。v0.1 包不要求该文件 | `scene_missing` / `scene_invalid` / `asset_missing` |

校验顺序不影响结果集合；但**所有问题一次返回**，方便创作者一次改对。路径类问题（R-PKG-2、3、4）发现后，后续对该路径的内容读取必须跳过。

构建与加载期还会产生以下问题码（同样属于 `PackageIssueCodes`）：

| 问题码 | 场景 |
| --- | --- |
| `credits_missing` | 分发构建时，`credit_notation` 为 required 的模型在 `CREDITS.md` 中没有出现（§7） |
| `clip_manifest_invalid` | 包根的 `clips.airoom.json` 缺失、schema 不符或无法解析；播放端记录警告后继续加载（ADR-0024） |

`settings.airoom.json`（目标）：文件存在时必须能解析为 `airoom.settings/0.1` 并通过 `spec/settings.md` 的结构、类型、默认值、范围、依赖与绑定校验。结构类错误等价于 `settings_invalid`，阻止安装与导出；未知绑定只给警告，不阻止播放。该规则随实现加入；现有 `P-*` 不覆盖。

## 7. 模型授权（VRM）

导入 VRM 时，编辑模式读取其授权元数据（只解析 glTF JSON 头部，不加载网格），写入 `manifest.models[]`：

```json
{ "path": "assets/avatar.vrm", "name": "…", "authors": ["…"], "license": "…",
  "avatar_permission": "everyone", "commercial_usage": "personalNonProfit",
  "allow_redistribution": true, "allow_excessively_violent_usage": false,
  "allow_excessively_sexual_usage": false, "credit_notation": "required" }
```

- 字段取自 VRM 1.0 的 meta（`avatarPermission`、`commercialUsage`、`allowRedistribution`、`allowExcessivelyViolentUsage`、`allowExcessivelySexualUsage`、`creditNotation` 等）；VRM 0.x 的对应字段映射到同名字段。
- 读取实现（`VrmLicenseReader`）只解析 GLB 的 JSON chunk，不加载网格与纹理；1.0（`VRMC_vrm.meta`）优先于 0.x（`VRM.meta`）。0.x 映射：`title`→`name`、`author`→`authors`、`licenseName`→`license`、`allowedUserName` 小写化后作为 `avatar_permission`、`commercialUssageName` 的 `Allow`/`Disallow`→`personalProfit`/`personalNonProfit`、`violentUssageName`/`sexualUssageName` 的 `Allow`/`Disallow`→true/false。0.x 没有重分发与署名开关，`allow_redistribution` 与 `credit_notation` 保持缺失。
- `allow_redistribution` 缺失或解析失败的 VRM 仍会登记到 `models[]`（路径与文件名），分发构建因此拒绝它，而不是当作未声明模型放行。
- **导出为可分发包时**（`ForDistribution`）：`allow_redistribution` 不为 true 的模型禁止导出（R-PKG-12）；`credit_notation` 为 required 时，`CREDITS.md` 必须存在并包含该模型的 `name` 或作者，否则导出失败（原因码 `credits_missing`）。
- `avatar_permission` 仅作提示：编辑模式在导入与导出时向创作者显示“AI 驱动是否算赋予人格”没有定论（见 ADR-0005 与设计书第 11 节）。

## 8. 往返保证（R-RT）

- **R-RT-1** 项目 → 导出包 → 打开：得到的 `RoomDefinition` 与项目里的逐字段相同（用 `RoomCanonicalizer.Normalize` 比较）。
- **R-RT-2** 同一项目内容两次导出，字节完全相同（§3）。
- **R-RT-3** 包 → 导入为项目 → 再导出：得到的 `manifest.files` 哈希与原包相同（除 `created`、`generator` 外）。

## 9. 库（Library）

- 目录结构：`{library}/{id}/{version}/`（包文件夹）和 `{library}/index.json`（已安装列表：id、version、title、installed_at、来源）。
- **安装** = 校验（`ForDistribution` 为 false 也要通过 R-PKG-1~11）→ 解压到临时目录（每个条目都经路径安全检查，目标必须位于临时目录内）→ 原子地改名到位 → 更新 `index.json`。失败时不得留下半成品。
- **卸载** = 删除对应目录并更新索引。
- 库永远不执行包里的任何东西。
- 同一 id 的不同版本可并存；播放器默认打开最高版本。
- Home/库使用包内 `preview.png` 作为封面；缺失时生成占位图。用户对房间设置的覆盖不写入库索引或包目录，单独保存在应用设置中（`settings.md` §3.1）。
- 早期版本不实现创意工坊、收藏与在线发现；库只管理本地导入的包。
