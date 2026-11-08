using System;
using System.Text.RegularExpressions;

namespace AIRoom.Host
{
    /// <summary>
    /// Text sanitizing for diagnostic packages (operations section 3): the token becomes ***,
    /// the home directory becomes ~ and webhook URLs lose their user info and query string.
    /// Logs never contain tokens or request bodies in the first place; this is a second line.
    /// </summary>
    internal static class Redaction
    {
        private static readonly Regex Bearer = new Regex(
            @"(?i)(authorization:\s*bearer\s+)[^\s]+", RegexOptions.Compiled);
        private static readonly Regex Url = new Regex(
            @"https?://[^\s""'<>]+", RegexOptions.Compiled);

        public static string Apply(string text, string token = null)
        {
            if (string.IsNullOrEmpty(text)) return text;

            if (!string.IsNullOrEmpty(token))
                text = text.Replace(token, "***");

            text = Bearer.Replace(text, "$1***");

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home))
            {
                text = text.Replace(home, "~");
                var slashed = home.Replace('\\', '/');
                if (!string.Equals(slashed, home, StringComparison.Ordinal))
                    text = text.Replace(slashed, "~");
            }

            return Url.Replace(text, SanitizeUrl);
        }

        private static string SanitizeUrl(Match match)
        {
            Uri uri;
            if (!Uri.TryCreate(match.Value, UriKind.Absolute, out uri)) return "***";
            var builder = new UriBuilder(uri)
            {
                UserName = string.Empty,
                Password = string.Empty,
                Query = string.Empty
            };
            return builder.Uri.ToString();
        }
    }
}
