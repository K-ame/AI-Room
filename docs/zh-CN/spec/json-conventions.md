# JSON 约定（v0.1）

所有对外的 JSON（Host 接口、MCP 工具结果、房间描述文件、快照文件）遵循同一套约定。**唯一的实现是 `AIRoom.Host.AirJson`**，Host、MCP 适配器和测试都用它，不要各写各的。

| 项目 | 约定 |
| --- | --- |
| 字段名 | snake_case（`duration_min`、`remaining_min`）。C# 属性是 PascalCase，由序列化器的命名策略转换，DTO 上**不加**任何序列化特性（这样 Core 不依赖序列化库，Unity 侧可以换 Newtonsoft.Json） |
| 字典的键 | 原样保留，不转换（例如状态键 `fill`、物件 id） |
| null | 写出时省略值为 null 的字段；读入时缺省等同 null |
| 未知字段 | 读入时忽略（向前兼容）。房间描述文件另外要求 `schema` 以 `airoom.room/` 开头 |
| 大小写 | 读入时属性名不区分大小写，写出时一律 snake_case |
| 时间 | `ObserveResult` 里是约定好的字符串（见 world-core §9）；快照里的 `DateTime` 用 ISO 8601 往返格式 |
| 中文 | 写出时不转义为 `\uXXXX`（`UnsafeRelaxedJsonEscaping`），省 token |
| 缩进 | 接口响应不缩进；状态文件与 `/state` 缩进 |

## 参考实现（AirJson）

```csharp
public static class AirJson
{
    public static readonly JsonSerializerOptions Compact = Create(false);
    public static readonly JsonSerializerOptions Indented = Create(true);

    private static JsonSerializerOptions Create(bool indented)
    {
        return new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = indented
        };
    }
}
```

## 版本

- 房间描述：`airoom.room/0.2`（`airoom.room/0.1` 由 `RoomMigrator` 迁移）；场景描述：`airoom.scene/0.1`；角色能力声明：`airoom.body/0.1`。不兼容的改动必须升版本号并写 ADR。
- 工具契约的权威来源是 `schemas/tools.json`；房间描述的权威来源是 `schemas/room.schema.json`。
