using System;
using System.IO;
using System.Text;
using System.Threading;

namespace AIRoom.Mcp
{
    internal static class Program
    {
        private const string DefaultUrl = "http://127.0.0.1:8765";

        /// <summary>
        /// stdio MCP adapter. Configuration comes from AIROOM_URL, AIROOM_TOKEN and
        /// AIROOM_TOKEN_FILE (docs/spec/mcp-shim.md section 1). Nothing but JSON-RPC
        /// is written to stdout; diagnostics go to stderr.
        /// </summary>
        private static int Main(string[] args)
        {
            try
            {
                Console.InputEncoding = new UTF8Encoding(false);
                Console.OutputEncoding = new UTF8Encoding(false);
                if (args.Length > 0 && args[0] == "--editor") return RunEditor(args);
                var baseUri = ResolveBaseUri();
                if (baseUri == null) return 2;

                string environmentToken = Environment.GetEnvironmentVariable("AIROOM_TOKEN");
                string tokenFile = ResolveTokenFile();
                Func<string> tokenProvider = () => ResolveToken(environmentToken, tokenFile);

                using (var client = new HttpRoomClient(baseUri, tokenProvider))
                {
                    var server = new McpServer(client, McpServer.LoadEmbeddedToolsJson());
                    server.RunAsync(Console.In, Console.Out, CancellationToken.None)
                        .GetAwaiter().GetResult();
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("airoom-mcp: " + ex.GetType().Name + ": " + ex.Message);
                return 1;
            }
        }

        private static int RunEditor(string[] args)
        {
            if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1])) return 2;
            string shell = null, assetRoot = null;
            bool offscreen = false;
            for (int i = 2; i < args.Length; i++)
            {
                if (args[i] == "--shell" && i + 1 < args.Length) shell = args[++i];
                else if (args[i] == "--asset-root" && i + 1 < args.Length) assetRoot = args[++i];
                else if (args[i] == "--offscreen") offscreen = true;
                else return 2;
            }
            var server = new McpServer(new EditorTools(args[1], shell, offscreen, assetRoot));
            server.RunAsync(Console.In, Console.Out, CancellationToken.None).GetAwaiter().GetResult();
            return 0;
        }

        private static Uri ResolveBaseUri()
        {
            string text = Environment.GetEnvironmentVariable("AIROOM_URL");
            if (string.IsNullOrWhiteSpace(text)) text = DefaultUrl;

            Uri uri;
            if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                Console.Error.WriteLine("airoom-mcp: AIROOM_URL must be an absolute http(s) URL, got: " + text);
                return null;
            }
            return uri;
        }

        private static string ResolveTokenFile()
        {
            string path = Environment.GetEnvironmentVariable("AIROOM_TOKEN_FILE");
            if (!string.IsNullOrWhiteSpace(path)) return ExpandHome(path.Trim());

            // v0.2 data directory first, then the v0.1 location (operations.md section 1).
            string dataToken = Path.Combine(DefaultDataDirectory(), "token");
            if (File.Exists(dataToken)) return dataToken;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".airoom", "token");
        }

        /// <summary>Matches HostDataPaths.DefaultDataDirectory; the two processes share the token.</summary>
        private static string DefaultDataDirectory()
        {
            if (OperatingSystem.IsWindows())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIRoom");
            if (OperatingSystem.IsMacOS())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library", "Application Support", "AIRoom");
            string xdg = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
            if (!string.IsNullOrEmpty(xdg)) return Path.Combine(xdg, "airoom");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local", "state", "airoom");
        }

        private static string ResolveToken(string environmentToken, string tokenFile)
        {
            if (!string.IsNullOrWhiteSpace(environmentToken))
            {
                return environmentToken.Trim();
            }

            try
            {
                if (File.Exists(tokenFile))
                {
                    string token = File.ReadAllText(tokenFile).Trim();
                    return token.Length == 0 ? null : token;
                }
            }
            catch (Exception)
            {
                // A missing or unreadable token is not fatal: tool calls report
                // that the room is unavailable until the Host writes its token.
            }
            return null;
        }

        private static string ExpandHome(string path)
        {
            if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (path.Length == 1) return home;
                return Path.Combine(home, path.Substring(2));
            }
            return path;
        }
    }
}
