using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace AIRoom.Tests
{
    /// <summary>
    /// Minimal test runner.
    ///   --list            list tests with their spec ids
    ///   --filter PREFIX   run only tests whose id starts with PREFIX (case-insensitive)
    ///   --strict          exit non-zero when any test is TODO (not implemented yet) or nothing matched
    /// PASS = passed, FAIL = failed, TODO = the feature under test is still a stub (NotImplementedException).
    /// </summary>
    internal static class Program
    {
        private sealed class TestCase
        {
            public string Id;
            public string Title;
            public Type Type;
            public MethodInfo Method;
        }

        private static int Main(string[] args)
        {
            bool list = args.Contains("--list");
            bool strict = args.Contains("--strict");
            string filter = ValueOf(args, "--filter");

            var tests = Discover()
                .Where(t => filter == null || t.Id.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(t => t.Id, StringComparer.Ordinal)
                .ToList();

            if (list)
            {
                foreach (var t in tests) Console.WriteLine(t.Id.PadRight(14) + t.Title);
                Console.WriteLine(tests.Count + " tests");
                return 0;
            }

            int pass = 0, fail = 0, todo = 0;
            foreach (var t in tests)
            {
                string status, detail;
                Run(t, out status, out detail);
                switch (status)
                {
                    case "PASS":
                        pass++;
                        Console.WriteLine("PASS  " + t.Id.PadRight(14) + t.Title);
                        break;
                    case "TODO":
                        todo++;
                        Console.WriteLine("TODO  " + t.Id.PadRight(14) + t.Title + "  (" + detail + ")");
                        break;
                    default:
                        fail++;
                        Console.WriteLine("FAIL  " + t.Id.PadRight(14) + t.Title);
                        foreach (var line in detail.Split('\n')) Console.WriteLine("        " + line.TrimEnd());
                        break;
                }
            }

            Console.WriteLine();
            Console.WriteLine(pass + " passed, " + fail + " failed, " + todo + " todo (of " + tests.Count + ")");
            if (fail > 0) return 1;
            if (strict && (todo > 0 || tests.Count == 0)) return 1;
            return 0;
        }

        private static string ValueOf(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        private static List<TestCase> Discover()
        {
            var result = new List<TestCase>();
            foreach (var type in typeof(Program).Assembly.GetTypes())
            {
                if (type.IsAbstract || type.GetConstructor(Type.EmptyTypes) == null) continue;
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    var spec = method.GetCustomAttribute<SpecAttribute>();
                    if (spec == null) continue;
                    result.Add(new TestCase { Id = spec.Id, Title = spec.Title, Type = type, Method = method });
                }
            }
            return result;
        }

        private static void Run(TestCase test, out string status, out string detail)
        {
            var task = Task.Run(() =>
            {
                var instance = Activator.CreateInstance(test.Type);
                var result = test.Method.Invoke(instance, null);
                if (result is Task t) t.GetAwaiter().GetResult();
            });

            try
            {
                if (!task.Wait(TimeSpan.FromSeconds(60)))
                {
                    status = "FAIL";
                    detail = "timeout after 60 s (deadlock?)";
                    return;
                }
                status = "PASS";
                detail = "";
            }
            catch (Exception ex)
            {
                var inner = Unwrap(ex);
                if (inner is NotImplementedException)
                {
                    var m = Regex.Match(inner.Message ?? "", @"WP-\d+");
                    status = "TODO";
                    detail = m.Success ? m.Value : "not implemented";
                }
                else if (inner is AssertionException)
                {
                    status = "FAIL";
                    detail = inner.Message;
                }
                else
                {
                    status = "FAIL";
                    var stack = (inner.StackTrace ?? "").Split('\n').Take(3);
                    detail = inner.GetType().Name + ": " + inner.Message + "\n" + string.Join("\n", stack);
                }
            }
        }

        private static Exception Unwrap(Exception ex)
        {
            while ((ex is AggregateException || ex is TargetInvocationException) && ex.InnerException != null)
                ex = ex.InnerException;
            return ex;
        }
    }
}
