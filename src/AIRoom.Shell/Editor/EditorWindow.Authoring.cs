using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Packaging;
using AIRoom.Settings;
using AIRoom.Shell.Data;
using AIRoom.Workbench;
using Path = System.IO.Path;

namespace AIRoom.Shell.Editor
{
    public partial class EditorWindow
    {
        private EditorPipe _authorPipe;
        private ProjectModels _models;
        private ProjectModels Models => _models ??= new ProjectModels(_project.Directory);
        internal bool StartWithAuthoring { get; set; }

        private void AuthorLink_Click(object sender, RoutedEventArgs e)
        {
            if (AuthorLink.IsChecked == true) StartAuthoring();
            else StopAuthoring();
        }

        private string AuthorCommand()
        {
            // PowerShell single quoted strings keep spaces, dollar signs and apostrophes in the path literal.
            static string Quote(string text) => "'" + text.Replace("'", "''") + "'";
            const string file = "airoom-mcp.exe";
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            string program = Path.Combine(root.FullName, file);
            if (!File.Exists(program) && root.Parent?.Parent?.Name == "bin")
            {
                string sibling = Path.GetFullPath(Path.Combine(root.FullName, "../../../../AIRoom.Mcp/bin",
                    root.Parent.Name, "net10.0", file));
                if (File.Exists(sibling)) program = sibling;
            }
            return "& " + Quote(File.Exists(program) ? program : file) + " --editor " + Quote(_project.Directory);
        }

        private void CopyConnection_Click(object sender, RoutedEventArgs e)
        {
            if (_authorPipe == null) return;
            try
            {
                Clipboard.SetText(AuthorCommand());
                ShowToast(EditorText.T("editor.aiCopied"));
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                ShowToast(EditorText.T("editor.aiCopyFailed"));
            }
        }

        private void StartAuthoring()
        {
            if (_document == null || _loadFailed || _authorPipe != null) return;
            try
            {
                var live = new LiveEditor(_document, () => _selectionKey, SurfaceCommand, _project.Avatars.Inspect);
                _authorPipe = new EditorPipe(_project.Directory, (request, ct) =>
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (_closed || _authorPipe == null || Viewport.IsDragging ||
                            CloseDialog.IsVisible || ImportConflictOverlay.IsVisible || MessageOverlay.IsVisible)
                            return new JsonObject { ["ok"] = false, ["error"] = "editor_busy" };
                        var reply = live.Execute(request);
                        string action = request["action"]?.ToString();
                        if (reply["ok"]?.GetValue<bool>() == true && action != "inspect" && action != "catalog")
                            AppendConsole("info", EditorText.T("editor.aiLabel") + " · " + action);
                        return reply;
                    }, DispatcherPriority.Background, ct).Task,
                    () => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_closed && !_document.IsDirty) Close();
                    })));
                AuthorLink.IsChecked = true;
            }
            catch (Exception ex)
            {
                ShellLog.Error("Editor connection failed", ex);
                AuthorLink.IsChecked = false;
                AppendConsole("error", ex.Message);
                if (StartWithAuthoring) Application.Current.Shutdown(1);
            }
        }

        private async void StopAuthoring()
        {
            var connection = _authorPipe;
            _authorPipe = null;
            if (connection == null) return;
            try { await connection.DisposeAsync(); }
            catch (Exception ex) { ShellLog.Error("Editor shutdown failed", ex); }
        }

        private object SurfaceCommand(EditorCommand command)
        {
            switch (command.Action)
            {
                case "select":
                    var selection = ResolveSelection(command.Selection) ??
                        throw new ArgumentException("Unknown selection key.");
                    ChangeSelection(selection, true);
                    if (command.Focus) FocusSelection();
                    return new { Selected = _selectionKey };
                case "capture":
                    return CaptureLayout(command.Camera, command.Width.Value, command.Height.Value);
                case "avatar":
                case "credits":
                    return ChangeAvatar(command.Asset, command.Action == "credits");
                case "asset":
                    if (EditorProject.IsVrm(command.Asset)) return DescribeAvatar(command.Asset);
                    if (!ScenePaths.IsSafeModel(command.Asset) || !_project.Assets.Contains(command.Asset))
                        throw new ArgumentException("Use a model path from the current project inventory.");
                    var model = Models.Get(command.Asset);
                    return new { command.Asset, command.Node, model.Issue, model.Nodes, Bounds = model.Bounds(command.Node) };
                case "import":
                    return ImportFromInbox(command.Inbox ?? command.Asset, command.Asset);
                case "model":
                    return CreateModel(command.Asset, command.Parts);
                case "save":
                case "export":
                    if (_document.IsDirty)
                    {
                        _project.Save(_document.Room, _document.Scene);
                        _document.MarkSaved();
                        UpdateDocumentState();
                        RefreshValidation();
                    }
                    if (command.Action == "export") return ExportForAuthor();
                    return new { Saved = true };
                case "close":
                    return new { Closing = true };
                default:
                    throw new ArgumentException("Unknown editor action.");
            }
        }

        private string AuthorFolder(string name)
        {
            var root = Path.Combine(_project.Directory, ".airoom-editor");
            var folder = Path.Combine(root, name);
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked editor directories are not supported.");
            Directory.CreateDirectory(folder);
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked editor directories are not supported.");
            return folder;
        }

        private object CreateModel(string name, ModelPart[] parts)
        {
            if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !ScenePaths.IsSafeModel("assets/" + name) ||
                !string.Equals(Path.GetExtension(name), ".glb", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use one new .glb file name.");
            var bytes = ModelBuilder.Build(parts);
            var path = Path.Combine(AuthorFolder("generated"), Guid.NewGuid().ToString("N") + ".glb");
            var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            try
            {
                using (output) output.Write(bytes);
                return ImportForAuthor(path, name);
            }
            finally { File.Delete(path); }
        }

        private object ImportFromInbox(string name, string destination)
        {
            if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !EditorProject.IsImportableAsset(name) ||
                string.IsNullOrWhiteSpace(destination))
                throw new ArgumentException("Provide one supported file name under .airoom-editor/inbox.");
            string source = Path.Combine(AuthorFolder("inbox"), name);
            if (!File.Exists(source) || (File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("The inbox asset must be a regular file.");
            return ImportForAuthor(source, destination);
        }

        private object ImportForAuthor(string source, string name)
        {
            string relative = _project.ImportAsset(source, name, false);
            _project.ReloadAssets();
            BuildAssetTiles();
            _clipsScanned = false;
            RefreshDocumentAssets();
            if (_bottomTab == "audio") RefreshAudioPanel();
            return new
            {
                Asset = relative,
                Avatar = EditorProject.IsVrm(relative) ? _project.Avatars.Inspect().Get(relative) : null
            };
        }

        private AvatarInventory ChangeAvatar(string asset, bool credit)
        {
            bool changed = credit ? _project.Avatars.Credit(asset) : _project.SelectAvatar(asset);
            if (changed)
            {
                _project.ReloadAssets();
                RefreshDocumentAssets();
            }
            return _project.Avatars.Inspect();
        }

        private object CaptureLayout(string cameraId, int width, int height)
        {
            var camera = cameraId == null ? _document.Room.PrimaryCamera() : FindCamera(cameraId);
            if (cameraId != null && camera == null) throw new ArgumentException("Unknown camera id.");
            // Render the current document directly, without waiting for Unity or changing the author's camera.
            var view = new SceneViewport { Width = width, Height = height };
            view.SetShowGrid(false);
            view.SetShowOverlays(false);
            view.SetProject(_document, Models);
            if (camera != null) view.PreviewCamera(camera);
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
            var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            image.Render(view);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            string path = Path.Combine(AuthorFolder("captures"), Guid.NewGuid().ToString("N") + ".png");
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) png.Save(output);
            return new
            {
                Path = path, Camera = camera?.Id, Renderer = "layout", Width = width, Height = height,
                view.MeshInstances, view.ProxyInstances
            };
        }

        private object ExportForAuthor()
        {
            var settings = AuthorSettingsValidator.ReadFile(
                Path.Combine(_project.Directory, AuthorSettingsValidator.FileName));
            if (settings.HasErrors) throw new InvalidOperationException(string.Join("\n", settings.Errors));
            var validation = _document.Validate();
            if (validation.HasErrors) throw new InvalidOperationException("Project validation failed. Run validate for details.");
            var clips = ClipPreflightReport.Check(_project, _document.Room);
            if (clips.Errors.Count != 0) throw new InvalidOperationException(string.Join("\n", clips.Errors));
            string output = Path.Combine(AuthorFolder("exports"), Guid.NewGuid().ToString("N") + ".airoom");
            BuildEditorPackage(output);
            return new { Path = output, Bytes = new FileInfo(output).Length, clips.Warnings };
        }

        private void BuildEditorPackage(string path)
        {
            var issues = _project.Avatars.Inspect().Models.SelectMany(model => model.Issues).ToList();
            if (issues.Count != 0) throw new PackageBuildException(issues[0].Message, issues);
            var builder = new PackageBuilder(new ShellJsonCodec());
            var generated = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                [ClipManifest.FileName] = ClipPackage.Encode(_project.Clips)
            };
            builder.Build(_project.Directory, path, generated);
        }
    }
}
