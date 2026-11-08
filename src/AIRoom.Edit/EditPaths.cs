using System;
using System.IO;

namespace AIRoom.Edit
{
    /// <summary>
    /// The per-user locations the CLI shares with the shell (operations section 1). Installing and
    /// launching playback must see the same library, state and token files the shell uses, otherwise an
    /// agent could install a room the shell cannot find or start a second, unrelated world.
    /// </summary>
    internal static class EditPaths
    {
        public const string DataFolderName = "AIRoom";
        public const string TokenFolderName = ".airoom";
        public const string TokenFileName = "token";

        public static string DataRoot
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    DataFolderName);
            }
        }

        public static string LibraryRoot
        {
            get { return Path.Combine(DataRoot, "library"); }
        }

        public static string LogsRoot
        {
            get { return Path.Combine(DataRoot, "logs"); }
        }

        public static string StateRoot
        {
            get { return Path.Combine(DataRoot, "state"); }
        }

        public static string TokenPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    TokenFolderName, TokenFileName);
            }
        }

        public static string SafeName(string value)
        {
            if (string.IsNullOrEmpty(value)) return "room";
            var builder = new System.Text.StringBuilder(value.Length);
            char[] invalid = Path.GetInvalidFileNameChars();
            foreach (char c in value)
                builder.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            return builder.ToString();
        }
    }
}
