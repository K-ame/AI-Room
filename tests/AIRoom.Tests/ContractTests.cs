using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIRoom.Core;
using AIRoom.Packaging;

namespace AIRoom.Tests
{
    /// <summary>
    /// Executable contract checks. These read repository files and compare them with
    /// the code: schemas against DTOs, specs against constants and the Host parser, ADR/test numbering against the
    /// tree. They must keep passing as the docs evolve; a failure means the document and the code have drifted.
    /// </summary>
    public sealed class ContractTests
    {
        private static readonly JsonDocumentOptions JsonOptions = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        [Spec("C-01", "tools.json step/plan/log schemas match the Core DTOs")]
        public void ToolSchemasMatchDtos()
        {
            using (var doc = ParseJson("schemas", "tools.json"))
            {
                var tools = doc.RootElement.GetProperty("tools").EnumerateArray()
                    .ToDictionary(t => t.GetProperty("name").GetString(), StringComparer.Ordinal);

                var plan = tools["room_plan"].GetProperty("inputSchema").GetProperty("properties");
                var step = plan.GetProperty("steps").GetProperty("items").GetProperty("properties");
                SameSet(DtoKeys(typeof(PlanStep)), JsonObjectKeys(step), "tools.json room_plan.steps.items");

                var planKeys = JsonObjectKeys(plan).Where(k => k != "steps");
                SameSet(DtoKeys(typeof(PlanRequest)).Where(k => k != "steps"), planKeys, "tools.json room_plan");

                var log = tools["room_log"].GetProperty("inputSchema").GetProperty("properties");
                SameSet(DtoKeys(typeof(LogRequest)), JsonObjectKeys(log), "tools.json room_log");
            }
        }

        [Spec("C-02", "room.schema.json definitions match the Core DTO property sets")]
        public void RoomSchemaMatchesDtos()
        {
            using (var doc = ParseJson("schemas", "room.schema.json"))
            {
                var root = doc.RootElement;
                var rootProperties = root.GetProperty("properties");
                SameSet(DtoKeys(typeof(RoomDefinition)), JsonObjectKeys(rootProperties), "room.schema.json root");
                SameSet(DtoKeys(typeof(StartDef)), JsonObjectKeys(rootProperties.GetProperty("start").GetProperty("properties")), "room.schema.json start");

                var defs = root.GetProperty("$defs");
                var mappings = new (string Def, Type Dto)[]
                {
                    ("zone", typeof(ZoneDef)),
                    ("object", typeof(ObjectDef)),
                    ("anchor", typeof(AnchorDef)),
                    ("affordance", typeof(AffordanceDef)),
                    ("facing", typeof(FacingDef)),
                    ("camera", typeof(CameraDef)),
                    ("approach_anchor", typeof(ApproachAnchorDef)),
                    ("performance", typeof(PerformanceDef)),
                    ("performance_match", typeof(PerformanceMatchDef)),
                    ("performance_body", typeof(PerformanceBodyDef)),
                    ("prop_clip", typeof(PropClipDef)),
                    ("micro_action", typeof(MicroActionDef)),
                    ("sound_cue", typeof(SoundCueDef)),
                    ("cue", typeof(CueDef)),
                    ("audio", typeof(AudioDef)),
                    ("ambient_audio", typeof(AmbientAudioDef)),
                    ("effect_audio", typeof(EffectAudioDef)),
                    ("audio_on", typeof(AudioOnDef))
                };
                foreach (var (def, dto) in mappings)
                    SameSet(DtoKeys(dto), JsonObjectKeys(defs.GetProperty(def).GetProperty("properties")), "room.schema.json $defs." + def);

                // vec3 has no DTO of its own: it describes the float[3] shape used by pos / look_at.
                var vec3 = defs.GetProperty("vec3");
                Assert.Equal("array", vec3.GetProperty("type").GetString(), "vec3 type");
                Assert.Equal(3, vec3.GetProperty("minItems").GetInt32(), "vec3 minItems");
                Assert.Equal(3, vec3.GetProperty("maxItems").GetInt32(), "vec3 maxItems");
            }
        }

        [Spec("C-03", "the sample room satisfies room.schema.json and RoomValidator")]
        public void SampleRoomMatchesSchema()
        {
            using (var schema = ParseJson("schemas", "room.schema.json"))
            using (var room = ParseJson("samples", "rooms", "studio_01.room.airoom.json"))
            {
                var errors = new List<string>();
                ValidateSchema(room.RootElement, schema.RootElement, schema.RootElement, "$", errors);
                Assert.Equal(0, errors.Count, string.Join("; ", errors));
            }

            var problems = RoomValidator.Validate(Fx.Room());
            Assert.Equal(0, problems.Count, string.Join("; ", problems));
        }

        [Spec("C-04", "Reasons, StepTypes and PackageIssueCodes equal the codes in the spec tables")]
        public void ConstantsMatchSpecTables()
        {
            string world = Read("docs", "spec", "world-core.md");
            SameSet(FirstColumnCodes(Section(world, "### 5.1", "### 5.2")), ConstStrings(typeof(StepTypes)), "world-core.md 5.1 step types");
            SameSet(FirstColumnCodes(Section(world, "### 5.2", "## 6.")), ConstStrings(typeof(Reasons)), "world-core.md 5.2 reason codes");

            string package = Section(Read("docs", "spec", "package-format.md"), "## 6.", "## 7.");
            SameSet(PackageTableCodes(package), ConstStrings(typeof(PackageIssueCodes)), "package-format.md section 6");
        }

        [Spec("C-05", "host-api.md section 1 matches the Host parser and its exposed option list")]
        public void HostOptionsMatchSpec()
        {
            string section = Section(Read("docs", "spec", "host-api.md"), "## 1.", "### 1.1");
            var documented = section.Split('\n')
                .Where(line => line.StartsWith("| `--", StringComparison.Ordinal))
                .Select(line => Backticks(line)[0].Split(' ')[0])
                .ToArray();

            string source = Read("src", "AIRoom.Host", "Program.cs");
            var parser = Regex.Matches(source, @"case ""(--[a-z-]+)"":")
                .Select(m => m.Groups[1].Value)
                .ToArray();

            SameSet(AIRoom.Host.Program.SupportedOptions, parser, "Program.SupportedOptions vs parser switch");
            SameSet(documented, parser, "host-api.md table vs parser switch");
        }

        [Spec("C-07", "THIRD_PARTY_NOTICES.md matches the projects: no PackageReference anywhere")]
        public void NoticesMatchProjects()
        {
            var projects = Directory.EnumerateFiles(Path.Combine(Fx.RepoRoot, "src"), "*.csproj", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(Path.Combine(Fx.RepoRoot, "tests"), "*.csproj", SearchOption.AllDirectories));
            foreach (string project in projects)
            {
                string relative = Path.GetRelativePath(Fx.RepoRoot, project).Replace('\\', '/');
                Assert.NotContains(File.ReadAllText(project), "<PackageReference", relative + " has a PackageReference");
            }

            string notices = Read("THIRD_PARTY_NOTICES.md");
            Assert.Contains(notices, ".NET BCL");
            Assert.Contains(notices, "no NuGet packages are used");
        }

        // ----------------------------------------------------------------- helpers

        private static JsonDocument ParseJson(params string[] parts)
        {
            string path = Path.Combine(new[] { Fx.RepoRoot }.Concat(parts).ToArray());
            return JsonDocument.Parse(File.ReadAllText(path), JsonOptions);
        }

        private static string Read(params string[] parts)
        {
            return Fx.ReadRepoFile(parts);
        }

        private static string Section(string text, string start, string end)
        {
            int begin = text.IndexOf(start, StringComparison.Ordinal);
            Assert.True(begin >= 0, "section not found: " + start);
            int finish = text.IndexOf(end, begin + start.Length, StringComparison.Ordinal);
            Assert.True(finish >= 0, "section end not found: " + end);
            return text.Substring(begin, finish - begin);
        }

        private static string[] Backticks(string text)
        {
            return Regex.Matches(text, "`([^`]+)`").Select(match => match.Groups[1].Value).ToArray();
        }

        private static string[] FirstColumnCodes(string table)
        {
            return table.Split('\n')
                .Select(line => Regex.Match(line, @"^\| `([a-z][a-z0-9_]*)` \|"))
                .Where(match => match.Success)
                .Select(match => match.Groups[1].Value)
                .ToArray();
        }

        private static string[] PackageTableCodes(string section)
        {
            var codes = new HashSet<string>(StringComparer.Ordinal);
            foreach (string line in section.Split('\n'))
            {
                if (line.StartsWith("| R-PKG-", StringComparison.Ordinal))
                {
                    var cells = line.Trim().Trim('|').Split('|');
                    Assert.True(cells.Length >= 3, "R-PKG row has fewer than three cells: " + line);
                    foreach (string code in Backticks(cells[2]))
                        if (Regex.IsMatch(code, "^[a-z][a-z0-9_]*$")) codes.Add(code);
                }
                else
                {
                    var match = Regex.Match(line, @"^\| `([a-z][a-z0-9_]*)` \|");
                    if (match.Success) codes.Add(match.Groups[1].Value);
                }
            }
            return codes.ToArray();
        }

        private static string[] DtoKeys(Type type)
        {
            return type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.GetIndexParameters().Length == 0)
                .Select(property => JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
        }

        private static string[] JsonObjectKeys(JsonElement element)
        {
            Assert.Equal(JsonValueKind.Object, element.ValueKind, "expected a JSON object");
            return element.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }

        private static string[] ConstStrings(Type type)
        {
            return type.GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(field => field.IsLiteral && !field.IsInitOnly && field.FieldType == typeof(string))
                .Select(field => (string)field.GetRawConstantValue())
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray();
        }

        private static void SameSet(IEnumerable<string> expected, IEnumerable<string> actual, string context)
        {
            var e = expected.OrderBy(value => value, StringComparer.Ordinal).ToList();
            var a = actual.OrderBy(value => value, StringComparer.Ordinal).ToList();
            if (e.SequenceEqual(a)) return;
            var missing = e.Except(a, StringComparer.Ordinal).ToList();
            var extra = a.Except(e, StringComparer.Ordinal).ToList();
            throw new AssertionException(context + ": missing [" + string.Join(", ", missing) + "], unexpected [" + string.Join(", ", extra) + "]");
        }

        // ----------------------------------------------------------------- a deliberately small JSON Schema subset

        private static void ValidateSchema(JsonElement value, JsonElement schema, JsonElement root, string path, List<string> errors)
        {
            schema = ResolveRef(schema, root);

            if (schema.TryGetProperty("oneOf", out var oneOf))
            {
                int matches = oneOf.EnumerateArray().Count(branch => Passes(value, branch, root));
                if (matches != 1) errors.Add(path + ": expected exactly one oneOf branch, got " + matches);
                return;
            }
            if (schema.TryGetProperty("anyOf", out var anyOf))
            {
                if (!anyOf.EnumerateArray().Any(branch => Passes(value, branch, root))) errors.Add(path + ": no anyOf branch matched");
                return;
            }

            if (schema.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String)
            {
                string type = typeElement.GetString();
                if (!MatchesType(value, type))
                {
                    errors.Add(path + ": expected " + type + " but was " + value.ValueKind);
                    return;
                }
            }

            if (schema.TryGetProperty("enum", out var enumElement) && enumElement.ValueKind == JsonValueKind.Array)
            {
                if (!enumElement.EnumerateArray().Any(candidate => JsonElement.DeepEquals(candidate, value)))
                    errors.Add(path + ": value " + value.GetRawText() + " is not in the enum");
            }

            if (value.ValueKind == JsonValueKind.Object)
            {
                JsonElement properties = default;
                bool hasProperties = schema.TryGetProperty("properties", out properties) && properties.ValueKind == JsonValueKind.Object;
                if (schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
                {
                    foreach (var name in required.EnumerateArray())
                        if (!value.TryGetProperty(name.GetString(), out _))
                            errors.Add(path + ": missing required property " + name.GetString());
                }
                if (schema.TryGetProperty("maxProperties", out var maxProperties) && value.EnumerateObject().Count() > maxProperties.GetInt32())
                    errors.Add(path + ": more than " + maxProperties.GetInt32() + " properties");

                bool hasAdditional = schema.TryGetProperty("additionalProperties", out var additional);
                foreach (var member in value.EnumerateObject())
                {
                    if (hasProperties && properties.TryGetProperty(member.Name, out var propertySchema))
                    {
                        ValidateSchema(member.Value, propertySchema, root, path + "." + member.Name, errors);
                    }
                    else if (hasAdditional)
                    {
                        if (additional.ValueKind == JsonValueKind.False)
                            errors.Add(path + ": unexpected property " + member.Name);
                        else if (additional.ValueKind == JsonValueKind.Object)
                            ValidateSchema(member.Value, additional, root, path + "." + member.Name, errors);
                    }
                }
            }

            if (value.ValueKind == JsonValueKind.Array)
            {
                int count = value.GetArrayLength();
                if (schema.TryGetProperty("minItems", out var minItems) && count < minItems.GetInt32())
                    errors.Add(path + ": fewer than " + minItems.GetInt32() + " items");
                if (schema.TryGetProperty("maxItems", out var maxItems) && count > maxItems.GetInt32())
                    errors.Add(path + ": more than " + maxItems.GetInt32() + " items");
                if (schema.TryGetProperty("items", out var items))
                {
                    int index = 0;
                    foreach (var item in value.EnumerateArray())
                    {
                        ValidateSchema(item, items, root, path + "[" + index + "]", errors);
                        index++;
                    }
                }
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                string text = value.GetString();
                if (schema.TryGetProperty("minLength", out var minLength) && text.Length < minLength.GetInt32())
                    errors.Add(path + ": shorter than " + minLength.GetInt32());
                if (schema.TryGetProperty("maxLength", out var maxLength) && text.Length > maxLength.GetInt32())
                    errors.Add(path + ": longer than " + maxLength.GetInt32());
                if (schema.TryGetProperty("pattern", out var pattern) && !Regex.IsMatch(text, pattern.GetString()))
                    errors.Add(path + ": does not match " + pattern.GetString());
            }

            if (value.ValueKind == JsonValueKind.Number)
            {
                double number = value.GetDouble();
                if (schema.TryGetProperty("minimum", out var minimum) && number < minimum.GetDouble())
                    errors.Add(path + ": " + number + " is below " + minimum.GetDouble());
                if (schema.TryGetProperty("maximum", out var maximum) && number > maximum.GetDouble())
                    errors.Add(path + ": " + number + " is above " + maximum.GetDouble());
            }
        }

        private static bool Passes(JsonElement value, JsonElement schema, JsonElement root)
        {
            var errors = new List<string>();
            ValidateSchema(value, schema, root, "$", errors);
            return errors.Count == 0;
        }

        private static bool MatchesType(JsonElement value, string type)
        {
            switch (type)
            {
                case "object": return value.ValueKind == JsonValueKind.Object;
                case "array": return value.ValueKind == JsonValueKind.Array;
                case "string": return value.ValueKind == JsonValueKind.String;
                case "number": return value.ValueKind == JsonValueKind.Number;
                case "integer":
                    return value.ValueKind == JsonValueKind.Number
                        && (value.TryGetInt64(out _) || (value.TryGetDouble(out double number) && number == Math.Floor(number)));
                case "boolean": return value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False;
                case "null": return value.ValueKind == JsonValueKind.Null;
                default: return false;
            }
        }

        private static JsonElement ResolveRef(JsonElement schema, JsonElement root)
        {
            if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("$ref", out var reference)) return schema;
            string pointer = reference.GetString();
            if (pointer == null || !pointer.StartsWith("#/", StringComparison.Ordinal)) return schema;
            var current = root;
            foreach (string raw in pointer.Substring(2).Split('/'))
            {
                string part = raw.Replace("~1", "/").Replace("~0", "~");
                if (!current.TryGetProperty(part, out current))
                    throw new AssertionException("unresolvable $ref " + pointer);
            }
            return current;
        }
    }
}
