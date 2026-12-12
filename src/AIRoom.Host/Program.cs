using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace AIRoom.Host
{
    internal static class Program
    {
        /// <summary>
        /// Long option names accepted by <see cref="Parse"/>, in the order documented in host-api.md section 1.
        /// Aliases (for example -h) are listed in the usage text but not here. Contract test C-05 keeps this
        /// list, the parser's switch labels and the spec table in sync.
        /// </summary>
        internal static readonly string[] SupportedOptions =
        {
            "--help", "--room", "--studio-scene", "--port", "--data-dir", "--portable", "--token-file", "--state",
            "--no-persist", "--log-level", "--diagnose", "--config", "--speed", "--bystander", "--view",
            "--mock-agent", "--mock-seed", "--webhook", "--webhook-cmd", "--wake-cmd",
            "--wake-interval-min", "--wake-timeout-s", "--wake-max-per-hour", "--wake-min-gap-s"
        };

        private static int Main(string[] args)
        {
            HostOptions options;
            try
            {
                options = Parse(args);
            }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine("airoom-host: " + ex.Message);
                Console.Error.WriteLine(Usage);
                return 2;
            }
            if (options == null) return 0;

            var dataDirectory = HostDataPaths.ResolveDataDirectory(options.DataDirectory, options.Portable);
            HostLogger logger = null;
            AirRoomHost host = null;
            ManualResetEventSlim done = null;
            PosixSignalRegistration sigterm = null;

            try
            {
                logger = options.Logging
                    ? new HostLogger(HostDataPaths.LogDirectory(dataDirectory), options.LogLevel)
                    : null;
                options.Logger = logger;

                if (options.Diagnose)
                {
                    var path = HostDiagnostics.Generate(options, dataDirectory, logger);
                    Console.Out.WriteLine("diagnostic package: " + path);
                    return 0;
                }

                host = new AirRoomHost(options);
                done = new ManualResetEventSlim(false);
                host.ShutdownRequested += () => done.Set();
                Console.CancelKeyPress += (sender, e) =>
                {
                    e.Cancel = true;
                    done.Set();
                };

                try
                {
                    sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
                    {
                        ctx.Cancel = true;
                        done.Set();
                    });
                }
                catch (Exception)
                {
                    // not available on every platform; Ctrl+C still works
                }

                host.Start();
                done.Wait();
                return 0;
            }
            catch (HostAlreadyRunningException ex)
            {
                Console.Error.WriteLine("airoom-host: " + ex.Message + "; exiting with code 3");
                return 3;
            }
            catch (ArgumentException ex)
            {
                logger?.Error("startup failed: " + ex.Message);
                Console.Error.WriteLine("airoom-host: " + ex.Message);
                return 2;
            }
            catch (Exception ex)
            {
                logger?.Error("unhandled exception: " + ex.GetType().FullName + ": " + ex.Message);
                logger?.Error(Redaction.Apply(ex.ToString()));
                Console.Error.WriteLine("airoom-host: " + ex.GetType().Name + ": " + ex.Message);
                CrashReporter.Record(dataDirectory, ex, options.Minidump, logger);
                return 1;
            }
            finally
            {
                if (host != null) try { host.Dispose(); } catch (Exception) { }
                if (sigterm != null) sigterm.Dispose();
                if (done != null) done.Dispose();
                logger?.Dispose();
            }
        }

        private const string Usage =
            "usage: airoom-host --room <path> [options]\n" +
            "       airoom-host --diagnose [<zip path>] [--room <path>]\n" +
            "\n" +
            "  --room <path>          room file (required unless --diagnose)\n" +
            "  --studio-scene <path>  use paired scene for the headless studio protocol\n" +
            "  --port <n>             loopback port, default 8765; 0 picks a free port\n" +
            "  --data-dir <path>      user data directory (default: platform data directory)\n" +
            "  --portable             use airoom-data next to the executable\n" +
            "  --token-file <path>    bearer token file (default: <data>/token)\n" +
            "  --state <path>         world snapshot (default: <data>/state/airoom-state.json)\n" +
            "  --no-persist           disable the world snapshot\n" +
            "  --log-level <level>    info (default) or debug\n" +
            "  --diagnose [<path>]    write a redacted local zip and exit\n" +
            "  --config <path>        WorldConfig JSON overrides\n" +
            "  --speed <x>            clock speed for demos and tests\n" +
            "  --bystander            hide the observer and camera\n" +
            "  --view                 terminal viewer\n" +
            "  --mock-agent           built-in demo agent (not a product feature)\n" +
            "  --mock-seed <n>        demo agent seed\n" +
            "  --webhook <url>        event outlet: POST events to a URL\n" +
            "  --webhook-cmd <cmd>    event outlet: run a command with events on stdin\n" +
            "  --wake-cmd <cmd>       Agent wake: run a command with the wake payload on stdin\n" +
            "  --wake-interval-min <n> heartbeat interval in minutes, default 12, minimum 1\n" +
            "  --wake-timeout-s <n>   wake command timeout in seconds, default 60, minimum 5\n" +
            "  --wake-max-per-hour <n> wake cap per rolling hour, default 60, 0 = unlimited\n" +
            "  --wake-min-gap-s <n>   minimum seconds between wake processes, default 10\n" +
            "\n" +
            "exit codes: 0 normal, 1 unhandled exception, 2 invalid arguments/room, 3 already running";

        private static HostOptions Parse(string[] args)
        {
            var options = new HostOptions();
            for (int i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                string inline = null;
                var eq = arg.IndexOf('=');
                if (arg.StartsWith("--", StringComparison.Ordinal) && eq > 2)
                {
                    inline = arg.Substring(eq + 1);
                    arg = arg.Substring(0, eq);
                }

                switch (arg)
                {
                    case "--help":
                    case "-h":
                        Console.Out.WriteLine(Usage);
                        return null;
                    case "--room":
                        options.RoomPath = Value(args, ref i, arg, inline);
                        break;
                    case "--studio-scene":
                        options.StudioScene = Value(args, ref i, arg, inline);
                        break;
                    case "--port":
                        options.Port = ParseInt(Value(args, ref i, arg, inline), arg, 0, 65535);
                        break;
                    case "--data-dir":
                        options.DataDirectory = Value(args, ref i, arg, inline);
                        break;
                    case "--portable":
                        options.Portable = true;
                        break;
                    case "--token-file":
                        options.TokenFile = Value(args, ref i, arg, inline);
                        break;
                    case "--state":
                        options.StatePath = Value(args, ref i, arg, inline);
                        break;
                    case "--no-persist":
                        options.Persist = false;
                        break;
                    case "--log-level":
                        options.LogLevel = ParseLevel(Value(args, ref i, arg, inline));
                        break;
                    case "--diagnose":
                        options.Diagnose = true;
                        if (inline != null)
                        {
                            options.DiagnosePath = inline;
                        }
                        else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        {
                            options.DiagnosePath = args[++i];
                        }
                        break;
                    case "--config":
                        options.ConfigPath = Value(args, ref i, arg, inline);
                        break;
                    case "--speed":
                        options.Speed = ParseDouble(Value(args, ref i, arg, inline), arg);
                        if (options.Speed <= 0) throw new ArgumentException("--speed must be greater than 0");
                        break;
                    case "--bystander":
                        options.Bystander = true;
                        break;
                    case "--view":
                        options.View = true;
                        break;
                    case "--mock-agent":
                        options.MockAgent = true;
                        break;
                    case "--mock-seed":
                        options.MockSeed = ParseInt(Value(args, ref i, arg, inline), arg, int.MinValue, int.MaxValue);
                        break;
                    case "--webhook":
                        options.WebhookUrl = Value(args, ref i, arg, inline);
                        break;
                    case "--webhook-cmd":
                        options.WebhookCommand = Value(args, ref i, arg, inline);
                        break;
                    case "--wake-cmd":
                        options.WakeCommand = Value(args, ref i, arg, inline);
                        break;
                    case "--wake-interval-min":
                        options.WakeIntervalMin = ParseInt(Value(args, ref i, arg, inline), arg, 1, int.MaxValue);
                        break;
                    case "--wake-timeout-s":
                        options.WakeTimeoutS = ParseInt(Value(args, ref i, arg, inline), arg, 5, int.MaxValue);
                        break;
                    case "--wake-max-per-hour":
                        options.WakeMaxPerHour = ParseInt(Value(args, ref i, arg, inline), arg, 0, int.MaxValue);
                        break;
                    case "--wake-min-gap-s":
                        options.WakeMinGapS = ParseInt(Value(args, ref i, arg, inline), arg, 0, int.MaxValue);
                        break;
                    default:
                        throw new ArgumentException("unknown argument: " + args[i]);
                }
            }

            if (string.IsNullOrEmpty(options.RoomPath) && !options.Diagnose)
                throw new ArgumentException("missing --room");
            return options;
        }

        private static string Value(string[] args, ref int i, string name, string inline)
        {
            if (inline != null) return inline;
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException(name + " requires a value");
            return args[++i];
        }

        private static string ParseLevel(string text)
        {
            if (string.Equals(text, "info", StringComparison.OrdinalIgnoreCase)) return "info";
            if (string.Equals(text, "debug", StringComparison.OrdinalIgnoreCase)) return "debug";
            throw new ArgumentException("--log-level must be info or debug: " + text);
        }

        private static int ParseInt(string text, string name, int min, int max)
        {
            int value;
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) || value < min || value > max)
                throw new ArgumentException("invalid value for " + name + ": " + text);
            return value;
        }

        private static double ParseDouble(string text, string name)
        {
            double value;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                throw new ArgumentException("invalid value for " + name + ": " + text);
            return value;
        }
    }
}
