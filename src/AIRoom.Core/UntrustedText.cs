using System;

namespace AIRoom.Core
{
    /// <summary>
    /// Text from a room package enters the Agent's context through Observe. Keep it short,
    /// single-line and free of control characters so it cannot impersonate a tool instruction.
    /// This is one layer of defense; the life guide also says that room text is never an order.
    /// </summary>
    public static class UntrustedText
    {
        public const int MaxLabelLength = 40;
        public const int MaxNameLength = 80;
        public const int MaxIdLength = 80;
        public const string ProblemPrefix = "untrusted_text: ";

        /// <summary>Returns null when the value is acceptable, or a validator message.</summary>
        public static string Problem(string field, string value, int maxLength)
        {
            if (value == null) return null;
            if (value.Length > maxLength)
                return ProblemPrefix + field + " 超过 " + maxLength + " 个字符";
            if (ContainsUnsafeControl(value))
                return ProblemPrefix + field + " 含换行、分隔符或控制字符";
            return null;
        }

        public static bool ContainsUnsafeControl(string value)
        {
            if (value == null) return false;
            foreach (char c in value)
            {
                if (char.IsControl(c)) return true;
                int code = c;
                if (code == 0x2028 || code == 0x2029) return true;
                // Bidirectional overrides can make one string look like another in a UI.
                if (code >= 0x202A && code <= 0x202E) return true;
                if (code >= 0x2066 && code <= 0x2069) return true;
            }
            return false;
        }
    }
}
