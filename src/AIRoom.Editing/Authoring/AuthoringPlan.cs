using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Editing.Authoring
{
    /// <summary>
    /// A declarative batch of edit commands produced by an authoring agent (docs/spec/authoring.md).
    /// The executor applies the operations in order on a deep copy of the project; this layer does no IO.
    /// </summary>
    public sealed class AuthoringPlan
    {
        public const string SchemaId = "airoom.edit-plan/0.1";

        public string Schema { get; set; }
        public string Description { get; set; }
        public List<AuthoringOperation> Operations { get; set; } = new List<AuthoringOperation>();
    }

    /// <summary>
    /// One operation in an authoring plan. Only the fields named by the operation's catalog entry are read;
    /// payloads reuse the Core DTOs so the wire format matches the project files (authoring.md section 3).
    /// </summary>
    public sealed class AuthoringOperation
    {
        public string Op { get; set; }

        // Identifiers and scalar arguments.
        public string Id { get; set; }
        public string NewId { get; set; }
        /// <summary>"zone" or "object" for rename_id.</summary>
        public string Kind { get; set; }
        public string ObjectId { get; set; }
        public string AnchorId { get; set; }
        public string Verb { get; set; }
        public string Key { get; set; }
        public string Value { get; set; }
        public List<string> Values { get; set; }
        public string ZoneId { get; set; }
        public string CameraId { get; set; }
        public string Role { get; set; }
        public string ParentId { get; set; }
        public string NodeId { get; set; }
        public bool? Visible { get; set; }

        // Payloads.
        public ZoneDef Zone { get; set; }
        public ObjectDef Object { get; set; }
        public AnchorDef Anchor { get; set; }
        public AffordanceDef Affordance { get; set; }
        public CameraDef Camera { get; set; }
        public StartDef Start { get; set; }
        public SceneInstance Instance { get; set; }
        public float[] Pos { get; set; }
        public float[] RotEulerDeg { get; set; }
        public float[] Scale { get; set; }
        public List<MaterialOverrideDef> MaterialOverrides { get; set; }
        public SceneLight Light { get; set; }
        public SceneEnvironment Environment { get; set; }
        public AmbientAudioDef Ambient { get; set; }
        public EffectAudioDef Effect { get; set; }
        public PerformanceDef Performance { get; set; }
        public CueDef Cue { get; set; }
    }

    public sealed class AuthoringOptions
    {
        /// <summary>
        /// Reject a plan that introduces validation errors the project did not already have (default true).
        /// Pre-existing errors do not block an authoring plan; the author may be fixing them incrementally.
        /// </summary>
        public bool RequireValidResult { get; set; } = true;
    }

    public sealed class AuthoringOperationResult
    {
        public int Index { get; set; }
        public string Op { get; set; }
        public bool Ok { get; set; }
        /// <summary>Machine-readable reason when <see cref="Ok"/> is false, for example "duplicate_id".</summary>
        public string Reason { get; set; }
        /// <summary>Human-readable detail from the rejected command.</summary>
        public string Message { get; set; }
    }

    public sealed class AuthoringResult
    {
        public bool Ok { get; set; }
        /// <summary>One of the error codes in authoring.md section 8; null on success.</summary>
        public string Error { get; set; }
        public string Message { get; set; }
        public int Applied { get; set; }
        public List<AuthoringOperationResult> Operations { get; set; } =
            new List<AuthoringOperationResult>();
        public ProjectValidation Validation { get; set; }
        /// <summary>Edited copy of the room; null when the plan was rejected. Never the caller's instance.</summary>
        public RoomDefinition Room { get; set; }
        /// <summary>Edited copy of the scene; null when the plan was rejected. Never the caller's instance.</summary>
        public SceneDefinition Scene { get; set; }
    }

    /// <summary>Machine-readable operation vocabulary; the CLI prints it and the executor reads the same table.</summary>
    public sealed class AuthoringOperationInfo
    {
        public string Op { get; set; }
        public string Description { get; set; }
        public List<string> Required { get; set; } = new List<string>();
    }
}
