using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Editing.Authoring;
using AIRoom.Packaging;

namespace AIRoom.Workbench;

public sealed class EditorCommand
{
    public string Action { get; set; }
    public string Revision { get; set; }
    public AuthoringPlan Plan { get; set; }
    public bool DryRun { get; set; }
    public string Selection { get; set; }
    public bool Focus { get; set; }
    public string Camera { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public string Asset { get; set; }
    public string Inbox { get; set; }
    public ModelPart[] Parts { get; set; }
    public string Node { get; set; }
    public string Op { get; set; }
    public string Verb { get; set; }
    public string Target { get; set; }
    public StudioRig Rig { get; set; }
    public int? SampleMs { get; set; }
}

/// <summary>Runs on the document owner's thread. Both transports use this command surface.</summary>
public sealed class LiveEditor
{
    private readonly ProjectDocument _document;
    private readonly Func<string> _selection;
    private readonly Func<EditorCommand, object> _surface;
    private readonly Func<AvatarInventory> _avatars;
    private readonly string _session = Guid.NewGuid().ToString("N");
    public string Revision => _session + "-" + _document.Revision;

    public LiveEditor(ProjectDocument document, Func<string> selection = null, Func<EditorCommand, object> surface = null,
        Func<AvatarInventory> avatars = null)
    {
        _document = document;
        _selection = selection;
        _surface = surface;
        _avatars = avatars;
    }
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        MaxDepth = 48
    };

    public JsonObject Execute(JsonObject input)
    {
        JsonObject Reply(object result = null, string error = null, string message = null)
            => JsonSerializer.SerializeToNode(new
            {
                Ok = error == null, Error = error, Message = message,
                Revision, Dirty = _document.IsDirty, _document.CanUndo, _document.CanRedo,
                Selection = _selection?.Invoke(), Result = result
            }, Json).AsObject();

        try
        {
            var request = input?.Deserialize<EditorCommand>(Json);
            if (request?.Action == null) return Reply(error: "invalid_request");
            if (request.Action != "apply" && (request.DryRun || request.Plan != null))
                return Reply(error: "unexpected_plan");

            if (request.Action == "capture")
            {
                if (request.Width is < 128 or > 3840 || request.Height is < 72 or > 2160)
                    return Reply(error: "invalid_size", message: "Use a width of 128–3840 and height of 72–2160 pixels.");
                request.Width ??= request.Height.HasValue ? (request.Height.Value * 16 + 4) / 9 : 960;
                request.Height ??= (request.Width.Value * 9 + 8) / 16;
            }
            else if (request.Width.HasValue || request.Height.HasValue) return Reply(error: "unexpected_size");
            if (request.Inbox != null && request.Action != "import") return Reply(error: "unexpected_inbox");

            switch (request.Action)
            {
                case "inspect":
                    return Reply(new
                    {
                        _document.Room, _document.Scene, Assets = _document.AvailableAssets,
                        Validation = _document.Validate(), Avatars = _avatars?.Invoke()
                    });
                case "catalog":
                    return Reply(EditorCatalog.Describe(request.Op));
                case "validate":
                    var validation = _document.Validate();
                    return Reply(new
                    {
                        validation.RoomProblems, validation.RoomWarnings, validation.SceneIssues, validation.HasErrors,
                        Avatars = _avatars?.Invoke()
                    });
                case "avatar" when request.Asset == null:
                    return _avatars == null ? Reply(error: "surface_unavailable") : Reply(_avatars());
                case "rehearse":
                    var report = Rehearsal.Run(_document.Snapshot(), request.Verb, request.Target, request.Rig, request.SampleMs);
                    return report.Choice == null
                        ? Reply(report, "action_unavailable", "Check before.targets for availability and reach diagnostics.")
                        : Reply(report);
                case "capture":
                case "asset":
                case "select":
                    break;
                case "apply":
                case "undo":
                case "redo":
                case "save":
                case "avatar":
                case "credits":
                case "import":
                case "model":
                case "export":
                case "close":
                    if (!string.Equals(request.Revision, Revision, StringComparison.Ordinal))
                        return Reply(error: "stale_revision", message: "Inspect the current document before editing.");
                    break;
                default:
                    return Reply(error: "unknown_action");
            }

            switch (request.Action)
            {
                case "apply":
                    if (request.Plan?.Operations?.Count > 512)
                        return Reply(error: "plan_too_large", message: "Use at most 512 operations per batch.");
                    var proposal = new AuthoringProposal(_document, request.Plan);
                    var result = proposal.Result;
                    if (!result.Ok)
                        return Reply(new { result.Operations, result.Validation }, result.Error, result.Message);
                    if (request.DryRun) return Reply(result);
                    if (!proposal.Apply()) return Reply(error: "stale_revision");
                    return Reply(new { result.Applied, result.Operations, result.Validation });
                case "undo":
                    if (!_document.CanUndo) return Reply(error: "nothing_to_undo");
                    _document.Undo();
                    return Reply();
                case "redo":
                    if (!_document.CanRedo) return Reply(error: "nothing_to_redo");
                    _document.Redo();
                    return Reply();
                default:
                    if (request.Action == "close" && _document.IsDirty)
                        return Reply(error: "unsaved_changes", message: "Save or undo changes before closing.");
                    if (_surface == null) return Reply(error: "surface_unavailable");
                    return Reply(_surface(request));
            }
        }
        catch (PackageBuildException ex) { return Reply(new { ex.Issues }, "export_blocked", ex.Message); }
        catch (JsonException ex) { return Reply(error: "invalid_request", message: ex.Message); }
        catch (ArgumentException ex) { return Reply(error: "invalid_argument", message: ex.Message); }
        catch (InvalidDataException ex) { return Reply(error: "invalid_data", message: ex.Message); }
        catch (InvalidOperationException ex) { return Reply(error: "operation_failed", message: ex.Message); }
        catch (IOException ex) { return Reply(error: "io_error", message: ex.Message); }
        catch (UnauthorizedAccessException ex) { return Reply(error: "access_denied", message: ex.Message); }
    }
}
