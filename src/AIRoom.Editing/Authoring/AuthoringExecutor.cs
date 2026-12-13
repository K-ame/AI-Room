using System;
using System.Collections.Generic;
using AIRoom.Core;
using AIRoom.Editing.Commands;

namespace AIRoom.Editing.Authoring
{
    /// <summary>
    /// The single operation vocabulary (docs/spec/authoring.md section 4). Each entry maps one plan
    /// operation to an existing edit command; there is no second way to change the documents.
    /// </summary>
    public static class AuthoringCatalog
    {
        internal sealed class RequiredField
        {
            public string Name;
            public bool AllowEmpty;
            public Func<AuthoringOperation, object> Read;
        }

        internal sealed class Entry
        {
            public AuthoringOperationInfo Info;
            public List<RequiredField> Fields;
            public Action<ProjectDocument, AuthoringOperation> Execute;
        }

        private static readonly List<Entry> Entries = Build();
        private static readonly List<AuthoringOperationInfo> Infos = BuildInfos();

        /// <summary>Fresh copies so callers cannot mutate the catalog through the returned objects.</summary>
        public static List<AuthoringOperationInfo> Describe()
        {
            var copy = new List<AuthoringOperationInfo>(Infos.Count);
            foreach (var info in Infos)
            {
                copy.Add(new AuthoringOperationInfo
                {
                    Op = info.Op,
                    Description = info.Description,
                    Required = new List<string>(info.Required)
                });
            }
            return copy;
        }

        internal static Entry Find(string op)
        {
            if (string.IsNullOrEmpty(op)) return null;
            foreach (var entry in Entries)
                if (string.Equals(entry.Info.Op, op, StringComparison.Ordinal)) return entry;
            return null;
        }

        internal static string FirstMissing(AuthoringOperation operation, Entry entry)
        {
            foreach (var field in entry.Fields)
            {
                object value = field.Read(operation);
                if (value == null) return field.Name;
                if (!field.AllowEmpty && value is string text && string.IsNullOrWhiteSpace(text))
                    return field.Name;
            }
            return null;
        }

        private static List<AuthoringOperationInfo> BuildInfos()
        {
            var infos = new List<AuthoringOperationInfo>(Entries.Count);
            foreach (var entry in Entries) infos.Add(entry.Info);
            return infos;
        }

        private static RequiredField Req(string name, Func<AuthoringOperation, object> read, bool allowEmpty = false)
        {
            return new RequiredField { Name = name, Read = read, AllowEmpty = allowEmpty };
        }

        private static void Add(List<Entry> entries, string op, string description,
            Action<ProjectDocument, AuthoringOperation> execute, params RequiredField[] fields)
        {
            var required = new List<string>(fields.Length);
            foreach (var field in fields) required.Add(field.Name);

            entries.Add(new Entry
            {
                Info = new AuthoringOperationInfo { Op = op, Description = description, Required = required },
                Fields = new List<RequiredField>(fields),
                Execute = execute
            });
        }

        private static List<Entry> Build()
        {
            var entries = new List<Entry>();

            // ---- room structure -------------------------------------------------

            Add(entries, "add_zone", "Append a zone.",
                (doc, op) => doc.Execute(new AddZone(op.Zone)),
                Req("zone", op => op.Zone));

            Add(entries, "remove_zone", "Remove a zone that nothing references.",
                (doc, op) => doc.Execute(new RemoveZone(op.Id)),
                Req("id", op => op.Id));

            Add(entries, "add_object", "Append an object without a scene instance.",
                (doc, op) => doc.Execute(new AddObject(op.Object)),
                Req("object", op => op.Object));

            Add(entries, "remove_object", "Remove an object that nothing references.",
                (doc, op) => doc.Execute(new RemoveObject(op.Id)),
                Req("id", op => op.Id));

            Add(entries, "add_object_with_instance",
                "Add an object and its scene instance atomically; missing transforms default to origin/identity.",
                (doc, op) => doc.Execute(new AddObjectWithInstance(op.Object, WithTransformDefaults(op.Instance))),
                Req("object", op => op.Object), Req("instance", op => op.Instance));

            Add(entries, "rename_id", "Rename a zone or object and rewrite every reference; kind is zone|object.",
                (doc, op) => doc.Execute(new RenameId(ParseKind(op.Kind), op.Id, op.NewId)),
                Req("kind", op => op.Kind), Req("id", op => op.Id), Req("new_id", op => op.NewId));

            Add(entries, "set_object_zone", "Move an object to a zone; omit zone_id to clear it.",
                (doc, op) => doc.Execute(new SetObjectZone(op.ObjectId, EmptyToNull(op.ZoneId))),
                Req("object_id", op => op.ObjectId));

            // ---- anchors, affordances and states --------------------------------

            Add(entries, "add_anchor", "Append an anchor to an object.",
                (doc, op) => doc.Execute(new AddAnchor(op.ObjectId, op.Anchor)),
                Req("object_id", op => op.ObjectId), Req("anchor", op => op.Anchor));

            Add(entries, "set_anchor", "Replace an anchor in place, keyed by its id.",
                (doc, op) => doc.Execute(new SetAnchor(op.ObjectId, op.Anchor)),
                Req("object_id", op => op.ObjectId), Req("anchor", op => op.Anchor));

            Add(entries, "remove_anchor", "Remove an anchor that nothing references.",
                (doc, op) => doc.Execute(new RemoveAnchor(op.ObjectId, op.AnchorId)),
                Req("object_id", op => op.ObjectId), Req("anchor_id", op => op.AnchorId));

            Add(entries, "move_anchor", "Move an anchor to a new [x, y, z] position.",
                (doc, op) => doc.Execute(new MoveAnchor(op.ObjectId, op.AnchorId, op.Pos)),
                Req("object_id", op => op.ObjectId), Req("anchor_id", op => op.AnchorId),
                Req("pos", op => op.Pos));

            Add(entries, "set_affordance", "Add or replace an object's affordance by verb.",
                (doc, op) => doc.Execute(new SetAffordance(op.ObjectId, op.Affordance)),
                Req("object_id", op => op.ObjectId), Req("affordance", op => op.Affordance));

            Add(entries, "remove_affordance", "Remove an affordance by verb.",
                (doc, op) => doc.Execute(new RemoveAffordance(op.ObjectId, op.Verb)),
                Req("object_id", op => op.ObjectId), Req("verb", op => op.Verb));

            Add(entries, "set_state_definition", "Set the allowed values of one state key.",
                (doc, op) => doc.Execute(new SetStateDefinition(op.ObjectId, op.Key, op.Values)),
                Req("object_id", op => op.ObjectId), Req("key", op => op.Key), Req("values", op => op.Values));

            Add(entries, "set_initial_state", "Set one initial state value.",
                (doc, op) => doc.Execute(new SetInitialState(op.ObjectId, op.Key, op.Value)),
                Req("object_id", op => op.ObjectId), Req("key", op => op.Key), Req("value", op => op.Value));

            // ---- cameras and start ----------------------------------------------

            Add(entries, "set_camera", "Add or replace a camera by id.",
                (doc, op) => doc.Execute(new SetCamera(op.Camera)),
                Req("camera", op => op.Camera));

            Add(entries, "remove_camera", "Remove the primary camera, or camera_id when given.",
                (doc, op) => doc.Execute(new RemoveCamera(EmptyToNull(op.CameraId))));

            Add(entries, "set_start", "Set the room's start point.",
                (doc, op) => doc.Execute(new SetStart(op.Start)),
                Req("start", op => op.Start));

            Add(entries, "set_camera_role", "Set a camera's director role; an empty role clears it.",
                (doc, op) => doc.Execute(new SetCameraRole(op.CameraId, op.Role ?? string.Empty)),
                Req("camera_id", op => op.CameraId), Req("role", op => op.Role, true));

            // ---- scene ----------------------------------------------------------

            Add(entries, "add_instance",
                "Append a scene instance backed by an existing asset; missing transforms default to origin/identity.",
                (doc, op) => doc.Execute(new AddInstance(WithTransformDefaults(op.Instance))),
                Req("instance", op => op.Instance));

            Add(entries, "remove_instance", "Remove a scene instance that nothing references.",
                (doc, op) => doc.Execute(new RemoveInstance(op.Id)),
                Req("id", op => op.Id));

            Add(entries, "set_transform", "Replace an instance's position, rotation and scale.",
                (doc, op) => doc.Execute(new SetTransform(op.Id, op.Pos, op.RotEulerDeg, op.Scale)),
                Req("id", op => op.Id), Req("pos", op => op.Pos),
                Req("rot_euler_deg", op => op.RotEulerDeg), Req("scale", op => op.Scale));

            Add(entries, "set_visible", "Show or hide a scene instance.",
                (doc, op) => doc.Execute(new SetVisible(op.Id, op.Visible.Value)),
                Req("id", op => op.Id), Req("visible", op => op.Visible));

            Add(entries, "set_instance_role", "Mark a scene instance as room_shell or floor. An empty role clears it.",
                (doc, op) => doc.Execute(new SetInstanceRole(op.Id, op.Role)),
                Req("id", op => op.Id), Req("role", op => op.Role, true));

            Add(entries, "set_object_node", "Bind an object to a scene instance; an empty node_id unbinds.",
                (doc, op) => doc.Execute(new SetObjectNode(op.ObjectId, EmptyToNull(op.NodeId))),
                Req("object_id", op => op.ObjectId));

            Add(entries, "reparent", "Move an instance under another; an empty parent_id makes it a root.",
                (doc, op) => doc.Execute(new Reparent(op.Id, EmptyToNull(op.ParentId))),
                Req("id", op => op.Id));

            Add(entries, "set_material_override", "Replace an instance's material overrides as a whole.",
                (doc, op) => doc.Execute(new SetMaterialOverride(op.Id, op.MaterialOverrides)),
                Req("id", op => op.Id), Req("material_overrides", op => op.MaterialOverrides));

            Add(entries, "add_light", "Append a scene light.",
                (doc, op) => doc.Execute(new AddLight(op.Light)),
                Req("light", op => op.Light));

            Add(entries, "set_light", "Replace a scene light in place by id.",
                (doc, op) => doc.Execute(new SetLight(op.Light)),
                Req("light", op => op.Light));

            Add(entries, "remove_light", "Remove a scene light by id.",
                (doc, op) => doc.Execute(new RemoveLight(op.Id)),
                Req("id", op => op.Id));

            Add(entries, "set_environment", "Replace the scene environment as a whole.",
                (doc, op) => doc.Execute(new SetEnvironment(op.Environment)),
                Req("environment", op => op.Environment));

            // ---- room audio ------------------------------------------------------

            Add(entries, "add_audio", "Add an ambient track or an effect; give exactly one of ambient|effect.",
                (doc, op) =>
                {
                    RequireOneAudio(op);
                    IEditCommand command = op.Ambient != null
                        ? (IEditCommand)new AddAudio(op.Ambient, doc.AvailableAssets)
                        : new AddAudio(op.Effect, doc.AvailableAssets);
                    doc.Execute(command);
                });

            Add(entries, "update_audio", "Replace an audio declaration by id; give exactly one of ambient|effect.",
                (doc, op) =>
                {
                    RequireOneAudio(op);
                    IEditCommand command = op.Ambient != null
                        ? (IEditCommand)new UpdateAudio(op.Id, op.Ambient, doc.AvailableAssets)
                        : new UpdateAudio(op.Id, op.Effect, doc.AvailableAssets);
                    doc.Execute(command);
                },
                Req("id", op => op.Id));

            Add(entries, "remove_audio", "Remove an ambient track or effect by id.",
                (doc, op) => doc.Execute(new RemoveAudio(op.Id)),
                Req("id", op => op.Id));

            // ---- performance layer ----------------------------------------------

            Add(entries, "set_performance", "Add or replace a performance by id.",
                (doc, op) => doc.Execute(new SetPerformance(op.Performance)),
                Req("performance", op => op.Performance));

            Add(entries, "remove_performance", "Remove a performance by id.",
                (doc, op) => doc.Execute(new RemovePerformance(op.Id)),
                Req("id", op => op.Id));

            Add(entries, "rename_clip", "Rename every clip reference in the performance layer.",
                (doc, op) => doc.Execute(new RenameClip(op.Id, op.NewId)),
                Req("id", op => op.Id), Req("new_id", op => op.NewId));

            Add(entries, "add_cue", "Append a camera cue.",
                (doc, op) => doc.Execute(new AddCue(op.Cue)),
                Req("cue", op => op.Cue));

            Add(entries, "set_cue", "Replace an existing cue in place, keeping declaration order.",
                (doc, op) => doc.Execute(new SetCue(op.Cue)),
                Req("cue", op => op.Cue));

            Add(entries, "remove_cue", "Remove a cue by id.",
                (doc, op) => doc.Execute(new RemoveCue(op.Id)),
                Req("id", op => op.Id));

            return entries;
        }

        private static IdKind ParseKind(string kind)
        {
            if (string.Equals(kind, "zone", StringComparison.OrdinalIgnoreCase)) return IdKind.Zone;
            if (string.Equals(kind, "object", StringComparison.OrdinalIgnoreCase)) return IdKind.Object;
            throw new EditException("invalid_argument", "kind must be zone or object: " + kind);
        }

        private static void RequireOneAudio(AuthoringOperation op)
        {
            if ((op.Ambient == null) == (op.Effect == null))
                throw new EditException("invalid_argument", "exactly one of ambient or effect is required");
        }

        private static string EmptyToNull(string value)
        {
            return string.IsNullOrEmpty(value) ? null : value;
        }

        /// <summary>
        /// Agents should not need to spell out an identity transform. The command layer still requires all
        /// three arrays, so the authoring adapter fills what the plan omitted.
        /// </summary>
        private static SceneInstance WithTransformDefaults(SceneInstance instance)
        {
            if (instance == null) return null;
            SceneInstance copy = SceneCloner.Instance(instance);
            if (copy.Pos == null) copy.Pos = new float[3];
            if (copy.RotEulerDeg == null) copy.RotEulerDeg = new float[3];
            if (copy.Scale == null) copy.Scale = new[] { 1f, 1f, 1f };
            return copy;
        }
    }

    /// <summary>
    /// Applies an <see cref="AuthoringPlan"/> on deep copies of the room and scene (authoring.md section 5).
    /// Nothing is written here: the caller decides whether to persist the returned documents.
    /// </summary>
    public static class AuthoringExecutor
    {
        public static AuthoringResult Execute(RoomDefinition room, SceneDefinition scene,
            IReadOnlyCollection<string> availableAssets, AuthoringPlan plan, AuthoringOptions options = null)
        {
            if (plan == null) return Reject("invalid_plan", "plan is null");
            if (string.IsNullOrEmpty(plan.Schema)) return Reject("invalid_plan", "schema is required");
            if (!string.Equals(plan.Schema, AuthoringPlan.SchemaId, StringComparison.Ordinal))
                return Reject("unsupported_schema", "unsupported schema: " + plan.Schema);
            if (plan.Operations == null || plan.Operations.Count == 0)
                return Reject("empty_plan", "operations must contain at least one operation");
            if (room == null) return Reject("invalid_plan", "room is null");
            if (scene == null) return Reject("invalid_plan", "scene is null");

            var document = new ProjectDocument(RoomCloner.Room(room), SceneCloner.Scene(scene), availableAssets);
            ProjectValidation baseline = document.Validate();
            var results = new List<AuthoringOperationResult>(plan.Operations.Count);

            for (int i = 0; i < plan.Operations.Count; i++)
            {
                AuthoringOperation operation = plan.Operations[i];
                var result = new AuthoringOperationResult
                {
                    Index = i,
                    Op = operation == null ? null : operation.Op
                };
                results.Add(result);

                if (operation == null)
                    return Fail("invalid_plan", "operation " + i + " is null", results);

                AuthoringCatalog.Entry entry = AuthoringCatalog.Find(operation.Op);
                if (entry == null)
                {
                    result.Reason = "unknown_op";
                    result.Message = "unknown op: " + operation.Op;
                    return Fail("unknown_op", result.Message, results);
                }

                string missing = AuthoringCatalog.FirstMissing(operation, entry);
                if (missing != null)
                {
                    result.Reason = "missing_field";
                    result.Message = operation.Op + " requires " + missing;
                    return Fail("missing_field", result.Message, results);
                }

                try
                {
                    entry.Execute(document, operation);
                    result.Ok = true;
                }
                catch (EditException ex)
                {
                    result.Reason = ex.Reason;
                    result.Message = ex.Message;
                    return Fail("op_failed", "#" + i + " " + operation.Op + ": " + ex.Message, results);
                }
                catch (Exception ex)
                {
                    result.Reason = "internal_error";
                    result.Message = ex.Message;
                    return Fail("internal_error", "#" + i + " " + operation.Op + ": " + ex.Message, results);
                }
            }

            ProjectValidation validation = document.Validate();
            bool requireValid = options == null || options.RequireValidResult;
            if (requireValid && IntroducesErrors(baseline, validation))
            {
                AuthoringResult rejected = Fail("invalid_result", "the plan introduces validation errors", results);
                rejected.Validation = validation;
                return rejected;
            }

            return new AuthoringResult
            {
                Ok = true,
                Applied = results.Count,
                Operations = results,
                Validation = validation,
                Room = document.Room,
                Scene = document.Scene
            };
        }

        private static bool IntroducesErrors(ProjectValidation before, ProjectValidation after)
        {
            var previousRoom = new HashSet<string>(StringComparer.Ordinal);
            foreach (string problem in before.RoomProblems ?? new List<string>())
                previousRoom.Add(problem);
            foreach (string problem in after.RoomProblems ?? new List<string>())
                if (!previousRoom.Contains(problem)) return true;

            var previousScene = new HashSet<string>(StringComparer.Ordinal);
            foreach (string key in SceneErrorKeys(before.SceneIssues)) previousScene.Add(key);
            foreach (string key in SceneErrorKeys(after.SceneIssues))
                if (!previousScene.Contains(key)) return true;

            return false;
        }

        private static IEnumerable<string> SceneErrorKeys(List<SceneIssue> issues)
        {
            foreach (SceneIssue issue in issues ?? new List<SceneIssue>())
            {
                if (issue == null || issue.Severity != SceneIssueSeverity.Error) continue;
                yield return (issue.Code ?? string.Empty) + "\u0000" + (issue.Path ?? string.Empty)
                    + "\u0000" + (issue.Message ?? string.Empty) + "\u0000" + (int)issue.Severity;
            }
        }

        private static AuthoringResult Reject(string error, string message)
        {
            return new AuthoringResult { Ok = false, Error = error, Message = message };
        }

        private static AuthoringResult Fail(string error, string message, List<AuthoringOperationResult> results)
        {
            return new AuthoringResult
            {
                Ok = false,
                Error = error,
                Message = message,
                Operations = results
            };
        }
    }
}
