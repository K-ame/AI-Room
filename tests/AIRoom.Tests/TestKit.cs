using System;
using System.Collections.Generic;
using System.Linq;

namespace AIRoom.Tests
{
    /// <summary>Marks a test and ties it to a clause of the specs in docs/spec. The id's prefix groups tests (W-PLAN, H-API, ...).</summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class SpecAttribute : Attribute
    {
        public string Id { get; }
        public string Title { get; }

        public SpecAttribute(string id, string title)
        {
            Id = id;
            Title = title;
        }
    }

    public sealed class AssertionException : Exception
    {
        public AssertionException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// Tiny assertion helpers (the test project deliberately has no NuGet dependencies).
    /// A NotImplementedException thrown by a stub is never swallowed: the runner reports such tests as TODO.
    /// </summary>
    public static class Assert
    {
        public static void True(bool condition, string message = null)
        {
            if (!condition) throw new AssertionException(message ?? "expected true");
        }

        public static void False(bool condition, string message = null)
        {
            if (condition) throw new AssertionException(message ?? "expected false");
        }

        public static void Equal<T>(T expected, T actual, string message = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new AssertionException(Prefix(message) + "expected <" + Show(expected) + "> but was <" + Show(actual) + ">");
        }

        public static void Null(object value, string message = null)
        {
            if (value != null) throw new AssertionException(Prefix(message) + "expected null but was <" + Show(value) + ">");
        }

        public static void NotNull(object value, string message = null)
        {
            if (value == null) throw new AssertionException(Prefix(message) + "expected a value but was null");
        }

        public static void Contains(string haystack, string needle, string message = null)
        {
            if (haystack == null || haystack.IndexOf(needle, StringComparison.Ordinal) < 0)
                throw new AssertionException(Prefix(message) + "expected text to contain <" + needle + "> but was <" + Short(haystack) + ">");
        }

        public static void NotContains(string haystack, string needle, string message = null)
        {
            if (haystack != null && haystack.IndexOf(needle, StringComparison.Ordinal) >= 0)
                throw new AssertionException(Prefix(message) + "expected text not to contain <" + needle + "> but was <" + Short(haystack) + ">");
        }

        public static void Near(double expected, double actual, double tolerance, string message = null)
        {
            if (Math.Abs(expected - actual) > tolerance)
                throw new AssertionException(Prefix(message) + "expected " + expected + " +/- " + tolerance + " but was " + actual);
        }

        public static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual, string message = null)
        {
            var e = (expected ?? Enumerable.Empty<T>()).ToList();
            var a = (actual ?? Enumerable.Empty<T>()).ToList();
            if (!e.SequenceEqual(a))
                throw new AssertionException(Prefix(message) + "expected [" + string.Join(", ", e.Select(x => Show(x))) + "] but was [" + string.Join(", ", a.Select(x => Show(x))) + "]");
        }

        /// <summary>Asserts that the action throws T (or a subclass). A NotImplementedException from a stub is rethrown so the test counts as TODO.</summary>
        public static T Throws<T>(Action action) where T : Exception
        {
            try
            {
                action();
            }
            catch (NotImplementedException) when (typeof(T) != typeof(NotImplementedException))
            {
                throw;
            }
            catch (Exception ex)
            {
                if (ex is T typed) return typed;
                throw new AssertionException("expected " + typeof(T).Name + " but got " + ex.GetType().Name + ": " + ex.Message);
            }
            throw new AssertionException("expected " + typeof(T).Name + " but nothing was thrown");
        }

        private static string Prefix(string message)
        {
            return message != null ? message + ": " : "";
        }

        private static string Show(object value)
        {
            if (value == null) return "null";
            if (value is string s) return "\"" + s + "\"";
            return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string Short(string s)
        {
            if (s == null) return "null";
            return s.Length <= 300 ? s : s.Substring(0, 300) + "...";
        }
    }
}
