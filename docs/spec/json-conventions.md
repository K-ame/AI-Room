# JSON conventions (v0.1)

All outward-facing JSON (Host API, MCP tool results, room description files, snapshot files) follows the same set of conventions. **The only implementation is `AIRoom.Host.AirJson`**; the Host, the MCP adapter, and the tests all use it — do not write separate ones.

| Item | Convention |
| --- | --- |
| Field names | snake_case (`duration_min`, `remaining_min`). C# properties are PascalCase and converted by the serializer's naming policy; **no** serialization attributes are added to DTOs (so Core does not depend on a serialization library, and the Unity side can switch to Newtonsoft.Json) |
| Dictionary keys | Preserved as-is, not converted (e.g. the state key `fill`, object ids) |
| null | Fields whose value is null are omitted on write; missing fields are treated as null on read |
| Unknown fields | Ignored on read (forward compatibility). Room description files additionally require `schema` to start with `airoom.room/` |
| Casing | Property names are case-insensitive on read and always snake_case on write |
| Time | In `ObserveResult` it is the agreed string format (see world-core §9); `DateTime` in snapshots uses the ISO 8601 round-trip format |
| Chinese | Not escaped to `\uXXXX` on write (`UnsafeRelaxedJsonEscaping`), saving tokens |
| Indentation | API responses are not indented; state files and `/state` are indented |

## Reference implementation (AirJson)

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

## Versions

- Room description: `airoom.room/0.2` (`airoom.room/0.1` is migrated by `RoomMigrator`); scene description: `airoom.scene/0.1`; character capability declaration: `airoom.body/0.1`. Incompatible changes must bump the version number and write an ADR.
- The authoritative source for the tool contract is `schemas/tools.json`; the authoritative source for the room description is `schemas/room.schema.json`.
