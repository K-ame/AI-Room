using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Editing.Authoring;
using AIRoom.Packaging;

namespace AIRoom.Edit
{
    /// <summary>An authoring session could not be opened; <see cref="Reason"/> is the error code in authoring.md section 8.</summary>
    public sealed class AuthoringSessionException : Exception
    {
        public string Reason { get; }

        public AuthoringSessionException(string reason, string message, Exception inner = null)
            : base(message, inner)
        {
            Reason = reason;
        }
    }

    /// <summary>The outcome of one apply call, shaped for the CLI's JSON output.</summary>
    public sealed class AuthoringApplyResult
    {
        /// <summary>The plan schema this result refers to (authoring.md section 8).</summary>
        public string Schema { get; set; } = AuthoringPlan.SchemaId;
        public bool Ok { get; set; }
        public string Error { get; set; }
        public string Message { get; set; }
        public bool DryRun { get; set; }
        public int Applied { get; set; }
        public List<AuthoringOperationResult> Operations { get; set; } =
            new List<AuthoringOperationResult>();
        public ProjectValidation Validation { get; set; }
        /// <summary>Project-relative files written by this call; empty for dry-run and no-op saves.</summary>
        public List<string> Wrote { get; set; } = new List<string>();
        /// <summary>Non-fatal problems noticed while loading the project (for example a bad clip manifest).</summary>
        public List<string> Warnings { get; set; } = new List<string>();
    }

    /// <summary>
    /// Opens a project for agent authoring: holds the session lock, loads room/scene/assets/clips, and
    /// applies plans through <see cref="AuthoringExecutor"/> (docs/spec/authoring.md). Does not talk to
    /// the Host, read tokens or call a model.
    /// </summary>
    public sealed class AuthoringSession : IDisposable
    {
        private const string LockDirectory = ".airoom-editor";
        private const string LockFileName = "session.lock";

        private FileStream _lock;

        public string Directory { get; private set; }
        public string RoomPath { get; private set; }
        public string ScenePath { get; private set; }
        public string LockPath { get; private set; }
        public PackageManifest Manifest { get; private set; }
        public RoomDefinition Room { get; private set; }
        public SceneDefinition Scene { get; private set; }
        public List<string> Assets { get; private set; }
        /// <summary>The editor clip library; export serializes it into the runtime clip map.</summary>
        public EditorClipLibrary Clips { get; private set; }
        public List<string> Warnings { get; private set; }

        private AuthoringSession() { }

        public static AuthoringSession Open(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                throw new AuthoringSessionException("project_missing", "project directory is required");
            string full = Path.GetFullPath(directory);
            if (!System.IO.Directory.Exists(full))
                throw new AuthoringSessionException("project_missing", "project directory does not exist: " + directory);

            var session = new AuthoringSession
            {
                Directory = full,
                Warnings = new List<string>()
            };
            session.AcquireLock();
            try
            {
                session.Load();
                return session;
            }
            catch
            {
                session.ReleaseLock();
                throw;
            }
        }

        /// <summary>Applies one plan. On success the canonical room and scene are written unless dry-run.</summary>
        public AuthoringApplyResult Apply(AuthoringPlan plan, bool dryRun = false, bool allowInvalid = false)
        {
            var options = new AuthoringOptions { RequireValidResult = !allowInvalid };
            AuthoringResult result = AuthoringExecutor.Execute(
                Room, Scene, AssetsForValidation(), plan, options);

            var output = new AuthoringApplyResult
            {
                Ok = result.Ok,
                Error = result.Error,
                Message = result.Message,
                DryRun = dryRun,
                Applied = result.Applied,
                Operations = result.Operations ?? new List<AuthoringOperationResult>(),
                Validation = result.Validation,
                Warnings = new List<string>(Warnings)
            };
            if (!result.Ok) return output;

            RoomDefinition canonicalRoom = RoomCanonicalizer.Normalize(result.Room);
            SceneDefinition canonicalScene = SceneCanonicalizer.Normalize(result.Scene);
            string roomText = JsonSerializer.Serialize(canonicalRoom, EditJson.Indented);
            string sceneText = JsonSerializer.Serialize(canonicalScene, EditJson.Indented);

            bool roomChanged = !TextEquals(File.Exists(RoomPath) ? File.ReadAllText(RoomPath) : null, roomText);
            bool sceneChanged = !TextEquals(File.Exists(ScenePath) ? File.ReadAllText(ScenePath) : null, sceneText);

            if (dryRun) return output;

            try
            {
                WriteDocuments(roomChanged, roomText, sceneChanged, sceneText);
            }
            catch (Exception ex)
            {
                output.Ok = false;
                output.Error = "write_failed";
                output.Message = ex.Message;
                return output;
            }

            if (roomChanged) output.Wrote.Add(Relative(RoomPath));
            if (sceneChanged) output.Wrote.Add(Relative(ScenePath));
            Room = canonicalRoom;
            Scene = canonicalScene;
            return output;
        }

        public void Dispose()
        {
            ReleaseLock();
        }

        private void AcquireLock()
        {
            string folder = Path.Combine(Directory, LockDirectory);
            System.IO.Directory.CreateDirectory(folder);
            LockPath = Path.Combine(folder, LockFileName);
            try
            {
                _lock = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new AuthoringSessionException(
                    "project_locked",
                    "the project is open in the editor or another authoring session", ex);
            }
        }

        private void ReleaseLock()
        {
            if (_lock == null) return;
            try { _lock.Dispose(); }
            catch { }
            _lock = null;
        }

        private void Load()
        {
            ProjectFiles files = ProjectFiles.Load(Directory);
            Manifest = files.Manifest;
            RoomPath = files.RoomPath;
            ScenePath = files.ScenePath;
            Room = files.Room;
            Scene = files.Scene;
            Assets = files.Assets;
            Clips = files.Clips;
            Warnings.AddRange(files.Warnings);
        }

        private IReadOnlyCollection<string> AssetsForValidation()
        {
            return Assets;
        }

        private void WriteDocuments(bool roomChanged, string roomText, bool sceneChanged, string sceneText)
        {
            string originalRoom = File.Exists(RoomPath) ? File.ReadAllText(RoomPath) : null;
            string roomTemp = RoomPath + ".tmp-" + Guid.NewGuid().ToString("N");
            string sceneTemp = ScenePath + ".tmp-" + Guid.NewGuid().ToString("N");

            try
            {
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(RoomPath));
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
                if (roomChanged) File.WriteAllText(roomTemp, roomText);
                if (sceneChanged) File.WriteAllText(sceneTemp, sceneText);

                if (roomChanged) File.Move(roomTemp, RoomPath, true);
                if (!sceneChanged) return;

                try
                {
                    File.Move(sceneTemp, ScenePath, true);
                }
                catch (Exception ex)
                {
                    if (roomChanged) Restore(RoomPath, originalRoom);
                    throw new IOException(
                        "could not replace " + ProjectFiles.SceneFileName + "; " +
                        ProjectFiles.RoomFileName + " was restored", ex);
                }
            }
            finally
            {
                TryDelete(roomTemp);
                TryDelete(sceneTemp);
            }
        }

        private static void Restore(string path, string text)
        {
            if (text == null) return;
            string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temporary, text);
                File.Move(temporary, path, true);
            }
            catch
            {
                // Best effort; the original exception still reports the failed save.
            }
            finally
            {
                TryDelete(temporary);
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { }
        }

        private string Relative(string path)
        {
            return Path.GetRelativePath(Directory, path).Replace('\\', '/');
        }

        private static bool TextEquals(string left, string right)
        {
            return string.Equals(left, right, StringComparison.Ordinal);
        }
    }
}
