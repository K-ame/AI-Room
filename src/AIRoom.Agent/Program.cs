using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace AIRoom.Agent
{
    /// <summary>
    /// airoom-agent: the reference wake client. It is deliberately a separate process
    /// from the Host so the client half of the contract can be inspected and replaced.
    /// Usage and the client contract are in docs/spec/agent-client.md.
    /// </summary>
    public static class Program
    {
        public static async Task<int> Main(string[] args)
        {
            try
            {
                Console.OutputEncoding = new UTF8Encoding(false);
            }
            catch (Exception)
            {
                // No console (redirected or service); keep going.
            }

            AgentOptions options;
            try
            {
                options = ParseOptions(args);
            }
            catch (AgentException ex)
            {
                Console.Error.WriteLine("错误: " + ex.Message);
                Console.Error.WriteLine();
                PrintUsage(Console.Error);
                return 2;
            }

            if (options == null) return 0;

            options.RunId = BuildRunId();
            Func<string> tokenProvider = CreateTokenProvider(options);
            if (string.IsNullOrWhiteSpace(tokenProvider()))
            {
                Console.Error.WriteLine("错误: 找不到房间令牌。");
                Console.Error.WriteLine("  先启动 airoom-host（首次启动会生成 %USERPROFILE%\\.airoom\\token），");
                Console.Error.WriteLine("  或用 --token-file / AIROOM_TOKEN 指定。");
                return 2;
            }

            string promptSource;
            string systemPrompt;
            try
            {
                systemPrompt = ResolvePrompt(options, out promptSource);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("错误: 读取提示词失败: " + ex.Message);
                return 2;
            }

            JsonArray tools;
            try
            {
                tools = AgentTools.BuildOpenAiTools(AgentTools.LoadEmbeddedJson("tools.json"));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("错误: 工具定义加载失败: " + ex.Message);
                return 2;
            }

            var runInfo = BuildRunInfo(options, promptSource);
            var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (sender, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cts.Cancel();
            };

            PrintHeader(options, promptSource);

            int exitCode = 0;
            WakeRunner runner = null;
            try
            {
                using (var recorder = new RunRecorder(options.OutputDir, runInfo, systemPrompt))
                using (var room = new RoomClient(new Uri(options.Url.TrimEnd('/') + "/"), tokenProvider))
                using (var llm = new LlmClient(options.BaseUrl, options.ApiKey, options.Model, options.Temperature))
                {
                    Console.WriteLine("记录: " + recorder.Root);
                    runner = new WakeRunner(options, room, llm, tools, systemPrompt, recorder);
                    await runner.RunAsync(cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                // Ctrl+C is a normal stop.
            }
            catch (LlmAuthException ex)
            {
                Console.Error.WriteLine("错误: " + ex.Message);
                Console.Error.WriteLine("  检查 AIROOM_AGENT_API_KEY / DEEPSEEK_API_KEY / OPENAI_API_KEY。");
                exitCode = 2;
            }
            catch (AgentException ex)
            {
                Console.Error.WriteLine("错误: " + ex.Message);
                exitCode = 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("错误: " + ex.GetType().Name + ": " + ex.Message);
                if (options.Verbose) Console.Error.WriteLine(ex);
                exitCode = 1;
            }

            if (runner != null)
            {
                PrintSummary(runner);
                if (runner.WakeCount > 0 && runner.SuccessfulWakes == 0) exitCode = 1;
            }
            return exitCode;
        }

        private static AgentOptions ParseOptions(string[] args)
        {
            var options = new AgentOptions
            {
                Url = Env("AIROOM_URL") ?? "http://127.0.0.1:8765",
                TokenFile = Env("AIROOM_AGENT_TOKEN_FILE") ?? Env("AIROOM_TOKEN_FILE"),
                PromptPath = Env("AIROOM_AGENT_PROMPT"),
                BaseUrl = Env("AIROOM_AGENT_BASE_URL") ?? "https://api.deepseek.com",
                Model = Env("AIROOM_AGENT_MODEL") ?? "deepseek-chat",
                ApiKey = Env("AIROOM_AGENT_API_KEY") ?? Env("DEEPSEEK_API_KEY") ?? Env("OPENAI_API_KEY")
            };

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                string inline;
                string key = SplitInline(arg, out inline);

                switch (key)
                {
                    case "--help":
                    case "-h":
                        PrintUsage(Console.Out);
                        return null;

                    case "--url":
                        options.Url = Value(args, ref i, arg, inline);
                        break;
                    case "--token-file":
                        options.TokenFile = Value(args, ref i, arg, inline);
                        break;
                    case "--prompt":
                        options.PromptPath = Value(args, ref i, arg, inline);
                        break;
                    case "--base-url":
                        options.BaseUrl = Value(args, ref i, arg, inline);
                        break;
                    case "--model":
                        options.Model = Value(args, ref i, arg, inline);
                        break;
                    case "--temperature":
                        options.Temperature = Double(Value(args, ref i, arg, inline), "--temperature");
                        break;
                    case "--out":
                        options.OutputDir = Value(args, ref i, arg, inline);
                        break;
                    case "--max-wakes":
                        options.MaxWakes = Int(Value(args, ref i, arg, inline), "--max-wakes");
                        break;
                    case "--once":
                        options.MaxWakes = 1;
                        break;
                    case "--duration-min":
                        options.DurationMin = Int(Value(args, ref i, arg, inline), "--duration-min");
                        break;
                    case "--min-sleep-min":
                        options.MinSleepMin = Int(Value(args, ref i, arg, inline), "--min-sleep-min");
                        break;
                    case "--max-sleep-min":
                        options.MaxSleepMin = Int(Value(args, ref i, arg, inline), "--max-sleep-min");
                        break;
                    case "--max-rounds":
                        options.MaxRounds = Int(Value(args, ref i, arg, inline), "--max-rounds");
                        break;
                    case "--stop-file":
                        options.StopFile = Value(args, ref i, arg, inline);
                        break;
                    case "--verbose":
                        options.Verbose = true;
                        break;
                    default:
                        throw new AgentException("未知参数: " + arg);
                }
            }

            if (options.MaxWakes < 0) throw new AgentException("--max-wakes 不能小于 0");
            if (options.DurationMin < 0) throw new AgentException("--duration-min 不能小于 0");
            if (options.MaxRounds < 1) throw new AgentException("--max-rounds 至少为 1");
            if (options.MinSleepMin < 1) throw new AgentException("--min-sleep-min 至少为 1");
            if (options.MaxSleepMin < options.MinSleepMin)
            {
                throw new AgentException("--max-sleep-min 不能小于 --min-sleep-min");
            }
            if (options.DefaultSleepMin < options.MinSleepMin) options.DefaultSleepMin = options.MinSleepMin;
            if (options.DefaultSleepMin > options.MaxSleepMin) options.DefaultSleepMin = options.MaxSleepMin;

            Uri uri;
            if (!Uri.TryCreate(options.Url, UriKind.Absolute, out uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new AgentException("--url 必须是绝对 http(s) 地址: " + options.Url);
            }
            return options;
        }

        private static Func<string> CreateTokenProvider(AgentOptions options)
        {
            return () =>
            {
                string fromEnv = Env("AIROOM_TOKEN");
                if (!string.IsNullOrWhiteSpace(fromEnv)) return fromEnv.Trim();

                foreach (string path in TokenPaths(options))
                {
                    try
                    {
                        if (!File.Exists(path)) continue;
                        string text = File.ReadAllText(path).Trim();
                        if (text.Length > 0) return text;
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
                return null;
            };
        }

        private static IEnumerable<string> TokenPaths(AgentOptions options)
        {
            if (!string.IsNullOrWhiteSpace(options.TokenFile))
            {
                yield return options.TokenFile;
                yield break;
            }

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(home))
            {
                home = Environment.GetEnvironmentVariable("USERPROFILE");
            }
            if (string.IsNullOrEmpty(home)) yield break;

            // Prefer a dedicated agent token when the user has one, then the v0.2 shared Host
            // token (operations.md section 1), then the v0.1 location.
            yield return Path.Combine(home, ".airoom", "agent-token");
            yield return Path.Combine(DefaultDataDirectory(), "token");
            yield return Path.Combine(home, ".airoom", "token");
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

        private static string ResolvePrompt(AgentOptions options, out string source)
        {
            if (!string.IsNullOrWhiteSpace(options.PromptPath))
            {
                string path = Path.GetFullPath(options.PromptPath);
                if (!File.Exists(path)) throw new FileNotFoundException("找不到提示词文件: " + path);
                source = path;
                return File.ReadAllText(path, Encoding.UTF8);
            }

            string besideExe = Path.Combine(AppContext.BaseDirectory, "Prompts", "life_guide.zh.md");
            if (File.Exists(besideExe))
            {
                source = besideExe;
                return File.ReadAllText(besideExe, Encoding.UTF8);
            }

            string inRepo = Path.Combine(Directory.GetCurrentDirectory(), "samples", "prompts", "life_guide.zh.md");
            if (File.Exists(inRepo))
            {
                source = inRepo;
                return File.ReadAllText(inRepo, Encoding.UTF8);
            }

            source = "embedded:life_guide.zh.md";
            return AgentTools.LoadEmbeddedJson("life_guide.zh.md");
        }

        private static JsonObject BuildRunInfo(AgentOptions options, string promptSource)
        {
            string version = typeof(Program).Assembly.GetName().Version == null
                ? "0.1.0"
                : typeof(Program).Assembly.GetName().Version.ToString(3);

            return new JsonObject
            {
                ["agent"] = "airoom-agent",
                ["version"] = version,
                ["started_at"] = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
                ["pid"] = Environment.ProcessId,
                ["os"] = RuntimeInformation.OSDescription,
                ["url"] = options.Url,
                ["base_url"] = options.BaseUrl,
                ["model"] = options.Model,
                ["temperature"] = options.Temperature,
                ["prompt"] = promptSource,
                ["out"] = Path.GetFullPath(options.OutputDir),
                ["run_id"] = options.RunId,
                ["max_wakes"] = options.MaxWakes,
                ["duration_min"] = options.DurationMin,
                ["max_rounds"] = options.MaxRounds,
                ["max_plan_retries"] = options.MaxPlanRetries,
                ["min_sleep_min"] = options.MinSleepMin,
                ["max_sleep_min"] = options.MaxSleepMin,
                ["default_sleep_min"] = options.DefaultSleepMin
            };
        }

        private static void PrintHeader(AgentOptions options, string promptSource)
        {
            Console.WriteLine("airoom-agent " + (typeof(Program).Assembly.GetName().Version == null
                ? "0.1.0"
                : typeof(Program).Assembly.GetName().Version.ToString(3)));
            Console.WriteLine("房间: " + options.Url);
            Console.WriteLine("模型: " + options.Model + " @ " + options.BaseUrl);
            Console.WriteLine("提示词: " + promptSource);
            Console.WriteLine("唤醒: " + (options.MaxWakes > 0 ? options.MaxWakes + " 次" : "不限")
                + (options.DurationMin > 0 ? "，最长 " + options.DurationMin + " 分钟" : ""));
            Console.WriteLine("按 Ctrl+C 停止。");
            Console.WriteLine();
        }

        private static void PrintSummary(WakeRunner runner)
        {
            Console.WriteLine();
            Console.WriteLine("===== 结束 =====");
            Console.WriteLine("唤醒: " + runner.WakeCount + " 次（成功 " + runner.SuccessfulWakes + "）");
            Console.WriteLine("计划: 接受 " + runner.AcceptedPlans + " / 拒绝 " + runner.RejectedPlans);
            Console.WriteLine("tokens: " + runner.PromptTokens + " prompt / " + runner.CompletionTokens + " completion");
        }

        private static void PrintUsage(TextWriter writer)
        {
            writer.WriteLine("airoom-agent — AIRoom 参考唤醒客户端");
            writer.WriteLine();
            writer.WriteLine("用法: airoom-agent [选项]");
            writer.WriteLine();
            writer.WriteLine("房间:");
            writer.WriteLine("  --url <url>               Host 地址（默认 http://127.0.0.1:8765，或 AIROOM_URL）");
            writer.WriteLine("  --token-file <path>       令牌文件（默认优先 ~/.airoom/agent-token，再 ~/.airoom/token）");
            writer.WriteLine();
            writer.WriteLine("模型（OpenAI Chat Completions 兼容）:");
            writer.WriteLine("  --base-url <url>          默认 https://api.deepseek.com（或 AIROOM_AGENT_BASE_URL）");
            writer.WriteLine("  --model <name>            默认 deepseek-chat（或 AIROOM_AGENT_MODEL）");
            writer.WriteLine("  --temperature <number>    默认 1.0");
            writer.WriteLine("  API Key: AIROOM_AGENT_API_KEY > DEEPSEEK_API_KEY > OPENAI_API_KEY");
            writer.WriteLine();
            writer.WriteLine("生活:");
            writer.WriteLine("  --prompt <path>           生活指引（默认随程序内置 life_guide.zh.md）");
            writer.WriteLine("  --min-sleep-min <n>       最短休眠分钟数（默认 5）");
            writer.WriteLine("  --max-sleep-min <n>       最长休眠分钟数（默认 60）");
            writer.WriteLine("  --max-rounds <n>          每次唤醒最多与模型往返几轮（默认 8）");
            writer.WriteLine();
            writer.WriteLine("运行:");
            writer.WriteLine("  --out <dir>               记录目录（默认 ./airroom-agent-run）");
            writer.WriteLine("  --once                    只唤醒一次");
            writer.WriteLine("  --max-wakes <n>           最多唤醒次数（0 为不限）");
            writer.WriteLine("  --duration-min <n>        最长运行分钟数（0 为不限）");
            writer.WriteLine("  --stop-file <path>        该文件出现后停止");
            writer.WriteLine("  --verbose                 出错时打印堆栈");
            writer.WriteLine("  -h, --help                显示本帮助");
            writer.WriteLine();
            writer.WriteLine("客户端契约见 docs/spec/agent-client.md。");
        }

        private static string Env(string name)
        {
            string value = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        private static string SplitInline(string arg, out string inline)
        {
            inline = null;
            if (arg == null || !arg.StartsWith("--", StringComparison.Ordinal)) return arg;
            int index = arg.IndexOf('=');
            if (index < 0) return arg;
            inline = arg.Substring(index + 1);
            return arg.Substring(0, index);
        }

        private static string Value(string[] args, ref int index, string arg, string inline)
        {
            if (inline != null) return inline;
            if (index + 1 >= args.Length) throw new AgentException(arg + " 缺少值");
            index++;
            return args[index];
        }

        private static int Int(string text, string what)
        {
            int value;
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                throw new AgentException(what + " 需要一个整数: " + text);
            }
            return value;
        }

        private static double Double(string text, string what)
        {
            double value;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                throw new AgentException(what + " 需要一个数字: " + text);
            }
            return value;
        }

        private static string BuildRunId()
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string suffix = Guid.NewGuid().ToString("N").Substring(0, 4);
            return "a" + stamp + "-" + suffix;
        }
    }
}
