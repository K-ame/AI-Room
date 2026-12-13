using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using AIRoom.Editing.Authoring;
using AIRoom.Workbench;

namespace AIRoom.Edit
{
    /// <summary>
    /// The airoom-edit command line (docs/spec/authoring.md section 2). Standard output carries exactly
    /// one JSON object; diagnostics go to standard error. Exit codes: 0 success, 1 rejected, 2 usage.
    /// </summary>
    internal static class Program
    {
        private const int ExitOk = 0;
        private const int ExitRejected = 1;
        private const int ExitUsage = 2;

        private const string HelpText =
            "airoom-edit " + AuthoringPlan.SchemaId + "\n" +
            "\n" +
            "Usage:\n" +
            "  airoom-edit create --project <new-dir> --id <package-id> --title <title> [--author <name>]\n" +
            "  airoom-edit live --project <dir> <action> [--request <file|->] [--revision <revision>]\n" +
            "  airoom-edit live --project <dir> import --source <model-or-audio-file> --revision <revision>\n" +
            "  airoom-edit ops [--op <operation>]\n" +
            "  airoom-edit apply --project <dir> --plan <file> [--dry-run] [--allow-invalid]\n" +
            "  airoom-edit export --project <dir> --out <file>\n" +
            "  airoom-edit install <package> [--library <dir>]\n" +
            "  airoom-edit play <id> [--version <v>] [--library <dir>]\n" +
            "  airoom-edit play --package <dir>\n" +
            "                 [--surface window|pet|wallpaper] [--seconds <n>] [--ready-delay <s>]\n" +
            "                 [--language <lang>] [--host <exe>] [--player <exe>]\n" +
            "\n" +
            "Exit codes: 0 success, 1 rejected, 2 usage.";

        public static int Main(string[] args)
        {
            try
            {
                Console.OutputEncoding = new UTF8Encoding(false);
                if (Console.IsInputRedirected) Console.InputEncoding = new UTF8Encoding(false);
            }
            catch
            {
                // Redirected output is UTF-8 already; a console that rejects the setter still works.
            }

            try
            {
                return Run(args ?? Array.Empty<string>());
            }
            catch (Exception ex)
            {
                // The one-JSON-object contract must survive even an unexpected failure.
                WriteResult(Failure("internal_error", ex.Message));
                return ExitRejected;
            }
        }

        private static int Run(string[] args)
        {
            if (args.Length == 0) return Usage("a command is required: create | live | ops | apply | export | install | play");
            string command = args[0];
            if (IsHelp(command))
            {
                WriteHelp();
                return ExitOk;
            }

            if (command == "live") return Live(args);
            if (command == "create") return Create(args);
            if (string.Equals(command, "ops", StringComparison.Ordinal)) return Ops(args);
            if (string.Equals(command, "apply", StringComparison.Ordinal)) return Apply(args);
            if (string.Equals(command, "export", StringComparison.Ordinal)) return Export(args);
            if (string.Equals(command, "install", StringComparison.Ordinal)) return Install(args);
            if (string.Equals(command, "play", StringComparison.Ordinal)) return Play(args);
            return Usage("unknown command: " + command);
        }

        private static int Live(string[] args)
        {
            string project = null, action = null, path = null, revision = null, source = null;
            for (int i = 1; i < args.Length; i++)
            {
                var arg = args[i];
                if (IsHelp(arg)) { WriteHelp(); return ExitOk; }
                if (arg == "--project" && TakeValue(args, ref i, out project)) continue;
                if (arg == "--request" && TakeValue(args, ref i, out path)) continue;
                if (arg == "--source" && source == null && TakeValue(args, ref i, out source)) continue;
                if (arg == "--revision" && TakeValue(args, ref i, out revision)) continue;
                if (arg.StartsWith("-", StringComparison.Ordinal) || action != null)
                    return Usage("unexpected argument: " + arg);
                action = arg;
            }
            if (project == null || action == null) return Usage("live requires --project and an action");
            if (source != null && action != "import") return Usage("--source is only available for live import");
            try
            {
                var input = path == null ? new JsonObject() : JsonSerializer.Deserialize<JsonObject>(
                    path == "-" ? Console.In.ReadToEnd() : File.ReadAllText(path), LiveEditor.Json);
                if (input == null || !input.TryAdd("action", action) ||
                    revision != null && !input.TryAdd("revision", revision))
                    return Usage("specify the action and revision only once");
                using var staged = source == null ? null : new AssetSources(Path.GetDirectoryName(Path.GetFullPath(source)))
                    .Stage(project, Path.GetFileName(source), (string)input["asset"]);
                if (staged != null)
                {
                    input["asset"] = staged.Name;
                    input["inbox"] = staged.Inbox;
                }
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(65));
                var response = EditorPipe.SendAsync(project, input, stop.Token).GetAwaiter().GetResult();
                WriteResult(response);
                return response["ok"]?.GetValue<bool>() == true ? ExitOk : ExitRejected;
            }
            catch (TimeoutException) { return Rejected("editor_offline", "Open airoom --ai-project <dir> first."); }
            catch (OperationCanceledException) { return Rejected("editor_timeout", "Inspect the editor before retrying."); }
            catch (JsonException ex) { return Rejected("invalid_request", ex.Message); }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or InvalidOperationException)
            { return Rejected("invalid_request", ex.Message); }
            catch (UnauthorizedAccessException ex) { return Rejected("access_denied", ex.Message); }
            catch (IOException ex) { return Rejected("io_error", ex.Message); }
        }

        private static int Create(string[] args)
        {
            var values = new Dictionary<string, string>();
            for (int i = 1; i < args.Length; i++)
            {
                string key = args[i];
                if (IsHelp(key)) { WriteHelp(); return ExitOk; }
                if (key != "--project" && key != "--id" && key != "--title" && key != "--author")
                    return Usage("unknown option: " + key);
                if (!TakeValue(args, ref i, out var value) || !values.TryAdd(key, value))
                    return Usage("expected one value for " + key);
            }
            if (!values.TryGetValue("--project", out var directory) || !values.TryGetValue("--id", out var id) ||
                !values.TryGetValue("--title", out var title))
                return Usage("create requires --project, --id and --title");
            try
            {
                var path = ProjectFactory.Create(directory, id, title, values.GetValueOrDefault("--author"));
                WriteResult(new { Ok = true, Project = path, Id = id, Title = title });
                return ExitOk;
            }
            catch (ArgumentException ex) { return Rejected("invalid_project", ex.Message); }
            catch (IOException ex) { return Rejected("create_failed", ex.Message); }
            catch (UnauthorizedAccessException ex) { return Rejected("create_failed", ex.Message); }
        }

        private static int Ops(string[] args)
        {
            if (args.Length == 2 && IsHelp(args[1]))
            {
                WriteHelp();
                return ExitOk;
            }
            if (args.Length != 1 && (args.Length != 3 || args[1] != "--op"))
                return Usage("ops accepts an optional --op <operation>");
            try
            {
                var output = EditorCatalog.Describe(args.Length == 3 ? args[2] : null);
                Console.Out.WriteLine(JsonSerializer.Serialize(output, EditJson.Compact));
                return ExitOk;
            }
            catch (ArgumentException ex) { return Usage(ex.Message); }
        }

        private static int Apply(string[] args)
        {
            string project = null;
            string planPath = null;
            bool dryRun = false;
            bool allowInvalid = false;

            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                switch (arg)
                {
                    case "--project":
                        if (!TakeValue(args, ref i, out project)) return Usage("--project requires a directory");
                        break;
                    case "--plan":
                        if (!TakeValue(args, ref i, out planPath)) return Usage("--plan requires a file");
                        break;
                    case "--dry-run":
                        dryRun = true;
                        break;
                    case "--allow-invalid":
                        allowInvalid = true;
                        break;
                    case "--help":
                    case "-h":
                        WriteHelp();
                        return ExitOk;
                    default:
                        return Usage("unknown option: " + arg);
                }
            }

            if (string.IsNullOrWhiteSpace(project)) return Usage("--project is required");
            if (string.IsNullOrWhiteSpace(planPath)) return Usage("--plan is required");

            AuthoringPlan plan;
            CliError planFailure = TryReadPlan(planPath, out plan);
            if (planFailure != null)
            {
                WriteResult(planFailure);
                return ExitRejected;
            }

            AuthoringSession session;
            try
            {
                session = AuthoringSession.Open(project);
            }
            catch (AuthoringSessionException ex)
            {
                return Rejected(ex.Reason, ex.Message);
            }

            using (session)
            {
                AuthoringApplyResult result = session.Apply(plan, dryRun, allowInvalid);
                WriteResult(result);
                return result.Ok ? ExitOk : ExitRejected;
            }
        }

        private static int Export(string[] args)
        {
            string project = null;
            string output = null;

            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                switch (arg)
                {
                    case "--project":
                        if (!TakeValue(args, ref i, out project)) return Usage("--project requires a directory");
                        break;
                    case "--out":
                        if (!TakeValue(args, ref i, out output)) return Usage("--out requires a file");
                        break;
                    case "--help":
                    case "-h":
                        WriteHelp();
                        return ExitOk;
                    default:
                        return Usage("unknown option: " + arg);
                }
            }

            if (string.IsNullOrWhiteSpace(project)) return Usage("--project is required");
            if (string.IsNullOrWhiteSpace(output)) return Usage("--out is required");

            ProjectExportResult result = ProjectExporter.Export(project, output);
            WriteResult(result);
            return result.Ok ? ExitOk : ExitRejected;
        }

        private static int Install(string[] args)
        {
            string package = null;
            string library = null;

            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                switch (arg)
                {
                    case "--library":
                        if (!TakeValue(args, ref i, out library)) return Usage("--library requires a directory");
                        break;
                    case "--help":
                    case "-h":
                        WriteHelp();
                        return ExitOk;
                    default:
                        if (arg.StartsWith("--", StringComparison.Ordinal))
                            return Usage("unknown option: " + arg);
                        if (package != null) return Usage("install takes exactly one package");
                        package = arg;
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(package)) return Usage("a package path is required");

            ProjectInstallResult result = ProjectInstaller.Install(package, library);
            WriteResult(result);
            return result.Ok ? ExitOk : ExitRejected;
        }

        private static int Play(string[] args)
        {
            var options = new PlayOptions();
            string id = null;

            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                switch (arg)
                {
                    case "--version":
                        if (!TakeValue(args, ref i, out var version)) return Usage("--version requires a value");
                        options.Version = version;
                        break;
                    case "--package":
                        if (!TakeValue(args, ref i, out var package))
                            return Usage("--package requires a directory");
                        options.PackageDirectory = package;
                        break;
                    case "--library":
                        if (!TakeValue(args, ref i, out var library))
                            return Usage("--library requires a directory");
                        options.LibraryRoot = library;
                        break;
                    case "--surface":
                        if (!TakeValue(args, ref i, out var surface))
                            return Usage("--surface requires window, pet or wallpaper");
                        options.Surface = surface;
                        break;
                    case "--seconds":
                        if (!TakeValue(args, ref i, out var seconds) ||
                            !double.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture,
                                out var secondsValue))
                            return Usage("--seconds requires a non-negative number");
                        options.Seconds = secondsValue;
                        break;
                    case "--ready-delay":
                        if (!TakeValue(args, ref i, out var delay) ||
                            !double.TryParse(delay, NumberStyles.Float, CultureInfo.InvariantCulture,
                                out var delayValue))
                            return Usage("--ready-delay requires a non-negative number");
                        options.ReadyDelayS = delayValue;
                        break;
                    case "--language":
                        if (!TakeValue(args, ref i, out var language))
                            return Usage("--language requires a value");
                        options.Language = language;
                        break;
                    case "--host":
                        if (!TakeValue(args, ref i, out var host))
                            return Usage("--host requires an executable");
                        options.HostExecutable = host;
                        break;
                    case "--player":
                        if (!TakeValue(args, ref i, out var player))
                            return Usage("--player requires an executable");
                        options.PlayerExecutable = player;
                        break;
                    case "--help":
                    case "-h":
                        WriteHelp();
                        return ExitOk;
                    default:
                        if (arg.StartsWith("--", StringComparison.Ordinal))
                            return Usage("unknown option: " + arg);
                        if (id != null) return Usage("play takes at most one installed package id");
                        id = arg;
                        break;
                }
            }

            options.Id = id;
            if (string.IsNullOrWhiteSpace(options.Id) && string.IsNullOrWhiteSpace(options.PackageDirectory))
                return Usage("play requires an installed package id or --package <dir>");

            var command = new PlaybackCommand();
            ConsoleCancelEventHandler cancel = (sender, e) =>
            {
                e.Cancel = true;
                command.RequestStop();
            };
            Console.CancelKeyPress += cancel;
            PlayResult result;
            try
            {
                result = command.Run(options);
            }
            finally
            {
                Console.CancelKeyPress -= cancel;
            }

            WriteResult(result);
            return result.Ok ? ExitOk : ExitRejected;
        }

        private static bool TakeValue(string[] args, ref int index, out string value)
        {
            value = null;
            if (index + 1 >= args.Length) return false;
            value = args[index + 1];
            index++;
            return !string.IsNullOrWhiteSpace(value);
        }

        /// <summary>Returns null on success, otherwise the rejected result to print.</summary>
        private static CliError TryReadPlan(string path, out AuthoringPlan plan)
        {
            plan = null;
            string text;
            try
            {
                text = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                return Failure("plan_missing", "could not read the plan: " + ex.Message);
            }

            try
            {
                plan = JsonSerializer.Deserialize<AuthoringPlan>(text, EditJson.Compact);
            }
            catch (JsonException ex)
            {
                return Failure("invalid_json", ex.Message);
            }

            if (plan == null) return Failure("invalid_plan", "plan is empty");
            return null;
        }

        private static int Usage(string message)
        {
            Console.Error.WriteLine("airoom-edit: " + message);
            Console.Error.WriteLine(HelpText);
            WriteResult(Failure("usage", message));
            return ExitUsage;
        }

        private static int Rejected(string error, string message)
        {
            WriteResult(Failure(error, message));
            return ExitRejected;
        }

        private static CliError Failure(string error, string message)
        {
            return new CliError { Ok = false, Error = error, Message = message };
        }

        private static void WriteResult(object result)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(result,
                result == null ? typeof(object) : result.GetType(), EditJson.Compact));
        }

        private static void WriteHelp()
        {
            Console.Error.WriteLine(HelpText);
        }

        private static bool IsHelp(string arg)
        {
            return string.Equals(arg, "--help", StringComparison.Ordinal) ||
                   string.Equals(arg, "-h", StringComparison.Ordinal);
        }

        /// <summary>Usage and plan-read failures that are not tied to an apply, export, install or play result.</summary>
        private sealed class CliError
        {
            public string Schema { get; set; } = "airoom.edit-cli/0.1";
            public bool Ok { get; set; }
            public string Error { get; set; }
            public string Message { get; set; }
        }
    }
}
