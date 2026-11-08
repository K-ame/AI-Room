using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Editing
{
    /// <summary>
    /// Deep-copies a room into a canonical form: dictionary entries re-inserted in ordinal key order, lists untouched
    /// (docs/spec/editor-model.md section 3).
    /// </summary>
    public static class RoomCanonicalizer
    {
        public static RoomDefinition Normalize(RoomDefinition room)
        {
            var copy = RoomCloner.Room(room);
            if (copy == null) return null;

            foreach (var obj in copy.Objects ?? new List<ObjectDef>())
            {
                if (obj == null) continue;
                obj.States = Sorted(obj.States);
                obj.State = Sorted(obj.State);
                obj.StateVisuals = SortedVisuals(obj.StateVisuals);
                foreach (var affordance in obj.Affordances ?? new List<AffordanceDef>())
                    if (affordance != null) affordance.Sets = Sorted(affordance.Sets);
            }
            return copy;
        }

        /// <summary>True when both rooms are field-for-field identical after normalization.</summary>
        public static bool AreEqual(RoomDefinition a, RoomDefinition b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;

            return a.Schema == b.Schema
                && a.Id == b.Id
                && a.Name == b.Name
                && EqStart(a.Start, b.Start)
                && EqList(a.Zones, b.Zones, EqZone)
                && EqList(a.Objects, b.Objects, EqObject)
                && EqList(a.Cameras, b.Cameras, EqCamera)
                && EqList(a.Performances, b.Performances, EqPerformance)
                && EqList(a.Cues, b.Cues, EqCue);
        }

        private static Dictionary<string, T> Sorted<T>(Dictionary<string, T> source)
        {
            if (source == null) return null;
            var keys = new List<string>(source.Keys);
            keys.Sort(StringComparer.Ordinal);
            var copy = new Dictionary<string, T>(source.Count);
            foreach (var key in keys) copy[key] = source[key];
            return copy;
        }

        private static Dictionary<string, Dictionary<string, string>> SortedVisuals(Dictionary<string, Dictionary<string, string>> source)
        {
            if (source == null) return null;
            var copy = new Dictionary<string, Dictionary<string, string>>(source.Count);
            var keys = new List<string>(source.Keys);
            keys.Sort(StringComparer.Ordinal);
            foreach (var key in keys) copy[key] = Sorted(source[key]);
            return copy;
        }

        private static bool EqStart(StartDef a, StartDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Anchor == b.Anchor && a.Zone == b.Zone && a.Posture == b.Posture;
        }

        private static bool EqZone(ZoneDef a, ZoneDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Id == b.Id
                && a.Label == b.Label
                && EqList(a.Purposes, b.Purposes, (x, y) => x == y)
                && a.Light == b.Light;
        }

        private static bool EqObject(ObjectDef a, ObjectDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Id == b.Id
                && a.Type == b.Type
                && a.Label == b.Label
                && a.Node == b.Node
                && a.Zone == b.Zone
                && a.Inferred == b.Inferred
                && a.Confirmed == b.Confirmed
                && EqList(a.Anchors, b.Anchors, EqAnchor)
                && EqList(a.Affordances, b.Affordances, EqAffordance)
                && EqStates(a.States, b.States)
                && EqMap(a.State, b.State)
                && EqVisuals(a.StateVisuals, b.StateVisuals);
        }

        private static bool EqAnchor(AnchorDef a, AnchorDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Id == b.Id && a.Pose == b.Pose && EqFloats(a.Pos, b.Pos) && EqFacing(a.Facing, b.Facing);
        }

        private static bool EqAffordance(AffordanceDef a, AffordanceDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Verb == b.Verb
                && a.Anchor == b.Anchor
                && EqMap(a.Sets, b.Sets)
                && a.DefaultDurationMin == b.DefaultDurationMin;
        }

        private static bool EqCamera(CameraDef a, CameraDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Id == b.Id
                && a.Label == b.Label
                && a.Node == b.Node
                && EqFloats(a.Pos, b.Pos)
                && EqFloats(a.LookAt, b.LookAt)
                && a.FovDeg == b.FovDeg
                && a.Primary == b.Primary
                && a.Role == b.Role
                && EqApproach(a.ApproachAnchor, b.ApproachAnchor);
        }

        private static bool EqPerformance(PerformanceDef a, PerformanceDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Id == b.Id
                && EqMatch(a.Match, b.Match)
                && EqBody(a.Body, b.Body)
                && EqList(a.Props, b.Props, EqProp)
                && EqList(a.Micro, b.Micro, EqMicro)
                && EqList(a.Sounds, b.Sounds, EqSound);
        }

        private static bool EqMatch(PerformanceMatchDef a, PerformanceMatchDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Verb == b.Verb && a.Object == b.Object && a.Anchor == b.Anchor;
        }

        private static bool EqBody(PerformanceBodyDef a, PerformanceBodyDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Clip == b.Clip && a.Loop == b.Loop;
        }

        private static bool EqProp(PropClipDef a, PropClipDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Object == b.Object && a.Clip == b.Clip && a.Start == b.Start && a.End == b.End;
        }

        private static bool EqMicro(MicroActionDef a, MicroActionDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Clip == b.Clip && a.At == b.At;
        }

        private static bool EqSound(SoundCueDef a, SoundCueDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.On == b.On && a.Clip == b.Clip && a.Volume == b.Volume
                && a.Loop == b.Loop && a.Spatial == b.Spatial;
        }

        private static bool EqCue(CueDef a, CueDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Id == b.Id && a.On == b.On && a.Segment == b.Segment && a.Gaze == b.Gaze
                && a.State == b.State && a.Camera == b.Camera && a.Priority == b.Priority
                && a.HoldS == b.HoldS && a.MinDwellS == b.MinDwellS;
        }

        private static bool EqApproach(ApproachAnchorDef a, ApproachAnchorDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return EqFloats(a.Pos, b.Pos) && EqFacing(a.Facing, b.Facing);
        }

        private static bool EqFacing(FacingDef a, FacingDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Object == b.Object && a.Yaw == b.Yaw;
        }

        private static bool EqFloats(float[] a, float[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private static bool EqList<T>(List<T> a, List<T> b, Func<T, T, bool> equal)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!equal(a[i], b[i])) return false;
            return true;
        }

        private static bool EqMap(Dictionary<string, string> a, Dictionary<string, string> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.Count != b.Count) return false;
            foreach (var pair in a)
            {
                string value;
                if (!b.TryGetValue(pair.Key, out value) || value != pair.Value) return false;
            }
            return true;
        }

        private static bool EqStates(Dictionary<string, List<string>> a, Dictionary<string, List<string>> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.Count != b.Count) return false;
            foreach (var pair in a)
            {
                List<string> values;
                if (!b.TryGetValue(pair.Key, out values) || !EqList(pair.Value, values, (x, y) => x == y)) return false;
            }
            return true;
        }

        private static bool EqVisuals(Dictionary<string, Dictionary<string, string>> a, Dictionary<string, Dictionary<string, string>> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.Count != b.Count) return false;
            foreach (var pair in a)
            {
                Dictionary<string, string> values;
                if (!b.TryGetValue(pair.Key, out values) || !EqMap(pair.Value, values)) return false;
            }
            return true;
        }
    }

    /// <summary>Upgrades older room JSON text to the current schema (editor-model.md section 4).</summary>
    public sealed class RoomMigrator
    {
        public const string CurrentSchema = SceneSchemas.RoomV2;

        /// <summary>
        /// Returns the JSON unchanged when it is already current. Throws <see cref="EditException"/> with reason
        /// "unsupported_schema" when the schema is missing, unknown, or newer than <see cref="CurrentSchema"/>.
        /// The actual v0.1 to v0.2 rewrite lives in Core so packaging can apply the same migration.
        /// </summary>
        public string Migrate(string json)
        {
            string migrated;
            string error;
            if (!RoomJsonMigrator.TryMigrate(json, out migrated, out error))
                throw new EditException("unsupported_schema", error);
            return migrated;
        }
    }

    /// <summary>Built by the engine layer from the loaded scene.</summary>
    public class SceneNodeInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public string ParentPath { get; set; }
        /// <summary>[x, y, z] center of the bounding box, in meters.</summary>
        public float[] Center { get; set; }
        /// <summary>[width, height, depth] of the bounding box, in meters.</summary>
        public float[] Size { get; set; }
    }

    public class InferenceSuggestion
    {
        public string ObjectId { get; set; }
        public string Type { get; set; }
        public string Label { get; set; }
        public List<AnchorDef> Anchors { get; set; } = new List<AnchorDef>();
        public List<AffordanceDef> Affordances { get; set; } = new List<AffordanceDef>();
        /// <summary>0 to 1.</summary>
        public double Confidence { get; set; }
        /// <summary>A human-readable explanation shown to the creator.</summary>
        public string Reason { get; set; }
    }

    /// <summary>Suggests objects, anchors and affordances for scene nodes. Suggestions are never applied automatically (R-INF-1).</summary>
    public interface IInferenceProvider
    {
        string Name { get; }
        List<InferenceSuggestion> Infer(IReadOnlyList<SceneNodeInfo> nodes);
    }

    /// <summary>Default zero-dependency provider based on node names and bounding boxes (editor-model.md R-INF-4).</summary>
    public sealed class RuleBasedInferenceProvider : IInferenceProvider
    {
        private const float SitHeight = 0.5f;
        private const float LieOffset = 0.4f;
        private const float StandOffset = 0.6f;

        private enum Kind
        {
            None,
            Chair,
            Sofa,
            Bed,
            Desk,
            Bookshelf,
            Window,
            Keyboard,
            Cup
        }

        public string Name => "rule-based";

        public List<InferenceSuggestion> Infer(IReadOnlyList<SceneNodeInfo> nodes)
        {
            var result = new List<InferenceSuggestion>();
            if (nodes == null) return result;

            var chairs = new List<SceneNodeInfo>();
            var built = new List<KeyValuePair<SceneNodeInfo, InferenceSuggestion>>();

            foreach (var node in nodes)
            {
                if (node == null) continue;
                var kind = Classify(node.Name);
                if (kind == Kind.None) continue;

                var suggestion = Build(node, kind);
                built.Add(new KeyValuePair<SceneNodeInfo, InferenceSuggestion>(node, suggestion));
                result.Add(suggestion);
                if (kind == Kind.Chair) chairs.Add(node);
            }

            foreach (var pair in built)
            {
                var type = pair.Value.Type;
                if (type != "desk" && type != "cup") continue;
                var chair = NearestChair(chairs, pair.Key);
                if (chair == null) continue;
                pair.Value.Affordances.Add(new AffordanceDef
                {
                    Verb = type == "desk" ? "use" : "drink",
                    Anchor = chair.Id + "/seat"
                });
            }

            return result;
        }

        private static Kind Classify(string name)
        {
            if (string.IsNullOrEmpty(name)) return Kind.None;
            if (Has(name, "chair", "椅")) return Kind.Chair;
            if (Has(name, "sofa", "沙发")) return Kind.Sofa;
            if (Has(name, "bed", "床")) return Kind.Bed;
            if (Has(name, "desk", "table", "桌")) return Kind.Desk;
            if (Has(name, "bookshelf", "shelf", "书架")) return Kind.Bookshelf;
            if (Has(name, "window", "窗")) return Kind.Window;
            if (Has(name, "piano", "keyboard", "琴")) return Kind.Keyboard;
            if (Has(name, "cup", "mug", "杯")) return Kind.Cup;
            return Kind.None;
        }

        private static bool Has(string text, params string[] keywords)
        {
            foreach (var keyword in keywords)
                if (text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static InferenceSuggestion Build(SceneNodeInfo node, Kind kind)
        {
            float cx = At(node.Center, 0);
            float cy = At(node.Center, 1);
            float cz = At(node.Center, 2);
            float h = At(node.Size, 1);
            float d = At(node.Size, 2);
            float top = cy + h / 2f;
            float seatY = Math.Min(top, SitHeight);

            var suggestion = new InferenceSuggestion
            {
                ObjectId = node.Id,
                Label = node.Name,
                Confidence = 0.9,
                Reason = "节点名称匹配 " + TypeName(kind)
            };

            switch (kind)
            {
                case Kind.Chair:
                    suggestion.Type = "chair";
                    AddAnchor(suggestion, "seat", "sit", cx, seatY, cz);
                    AddVerb(suggestion, "sit", "seat");
                    break;

                case Kind.Sofa:
                    suggestion.Type = "sofa";
                    AddAnchor(suggestion, "seat", "sit", cx, seatY, cz);
                    AddAnchor(suggestion, "lie", "lie", cx, seatY, cz + LieOffset);
                    AddVerb(suggestion, "sit", "seat");
                    AddVerb(suggestion, "lie", "lie");
                    break;

                case Kind.Bed:
                    suggestion.Type = "bed";
                    AddAnchor(suggestion, "lie", "lie", cx, top, cz);
                    AddAnchor(suggestion, "sit", "sit", cx, top, cz);
                    AddVerb(suggestion, "lie", "lie");
                    AddVerb(suggestion, "sit", "sit");
                    break;

                case Kind.Desk:
                    suggestion.Type = "desk";
                    break;

                case Kind.Bookshelf:
                    suggestion.Type = "bookshelf";
                    AddAnchor(suggestion, "front", "stand", cx, 0, cz + d / 2f + StandOffset);
                    AddVerb(suggestion, "read", "front");
                    break;

                case Kind.Window:
                    suggestion.Type = "window";
                    AddAnchor(suggestion, "front", "stand", cx, 0, cz + d / 2f + StandOffset);
                    AddVerb(suggestion, "look_out", "front");
                    break;

                case Kind.Keyboard:
                    suggestion.Type = "keyboard_instrument";
                    AddAnchor(suggestion, "front", "stand", cx, 0, cz + d / 2f + StandOffset);
                    AddVerb(suggestion, "play", "front");
                    break;

                case Kind.Cup:
                    suggestion.Type = "cup";
                    break;
            }

            return suggestion;
        }

        private static string TypeName(Kind kind)
        {
            switch (kind)
            {
                case Kind.Chair: return "chair";
                case Kind.Sofa: return "sofa";
                case Kind.Bed: return "bed";
                case Kind.Desk: return "desk";
                case Kind.Bookshelf: return "bookshelf";
                case Kind.Window: return "window";
                case Kind.Keyboard: return "keyboard_instrument";
                case Kind.Cup: return "cup";
                default: return "unknown";
            }
        }

        private static void AddAnchor(InferenceSuggestion suggestion, string id, string pose, float x, float y, float z)
        {
            suggestion.Anchors.Add(new AnchorDef { Id = id, Pose = pose, Pos = new[] { x, y, z } });
        }

        private static void AddVerb(InferenceSuggestion suggestion, string verb, string anchor)
        {
            suggestion.Affordances.Add(new AffordanceDef { Verb = verb, Anchor = anchor });
        }

        private static SceneNodeInfo NearestChair(List<SceneNodeInfo> chairs, SceneNodeInfo node)
        {
            SceneNodeInfo best = null;
            double bestDistance = 0;

            foreach (var chair in chairs)
            {
                double dx = At(chair.Center, 0) - At(node.Center, 0);
                double dz = At(chair.Center, 2) - At(node.Center, 2);
                double distance = dx * dx + dz * dz;
                if (best == null || distance < bestDistance
                    || (distance == bestDistance && string.CompareOrdinal(chair.Id, best.Id) < 0))
                {
                    best = chair;
                    bestDistance = distance;
                }
            }
            return best;
        }

        private static float At(float[] values, int index)
        {
            return values != null && values.Length > index ? values[index] : 0f;
        }
    }
}
