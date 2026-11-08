using System;
using System.IO;
using System.Text;

namespace AIRoom.Unity
{
    internal enum AvatarFormat
    {
        Unknown,
        Vrm0,
        Vrm1
    }

    /// <summary>
    /// Reads the glTF JSON chunk of an avatar file and reports which VRM generation it carries.
    ///
    /// VRM 0.x declares a "VRM" extension; VRM 1.0 declares "VRMC_vrm". The two are loaded by
    /// different UniVRM importers, so the choice must be made before either importer runs.
    /// </summary>
    internal static class VrmFormat
    {
        private const uint GlbMagic = 0x46546C67; // "glTF"
        private const uint JsonChunkType = 0x4E4F534A; // "JSON"
        private const int MaxJsonBytes = 64 * 1024 * 1024;

        public static AvatarFormat Detect(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    string json = ReadJson(stream);
                    if (string.IsNullOrEmpty(json)) return AvatarFormat.Unknown;
                    if (json.IndexOf("\"VRMC_vrm\"", StringComparison.Ordinal) >= 0)
                        return AvatarFormat.Vrm1;
                    if (HasKey(json, "VRM")) return AvatarFormat.Vrm0;
                    return AvatarFormat.Unknown;
                }
            }
            catch (IOException) { return AvatarFormat.Unknown; }
            catch (UnauthorizedAccessException) { return AvatarFormat.Unknown; }
        }

        private static string ReadJson(Stream stream)
        {
            // Some tools write plain .gltf JSON with a .vrm/.glb name; accept it as well.
            int first = stream.ReadByte();
            stream.Seek(0, SeekOrigin.Begin);
            if (first == '{') return ReadText(stream);

            var header = new byte[12];
            if (!ReadExactly(stream, header, header.Length)) return null;
            if (BitConverter.ToUInt32(header, 0) != GlbMagic) return null;

            var chunkHeader = new byte[8];
            if (!ReadExactly(stream, chunkHeader, chunkHeader.Length)) return null;
            uint chunkLength = BitConverter.ToUInt32(chunkHeader, 0);
            uint chunkType = BitConverter.ToUInt32(chunkHeader, 4);
            if (chunkType != JsonChunkType || chunkLength == 0 || chunkLength > MaxJsonBytes) return null;

            var json = new byte[chunkLength];
            if (!ReadExactly(stream, json, json.Length)) return null;
            return Encoding.UTF8.GetString(json);
        }

        private static string ReadText(Stream stream)
        {
            if (stream.Length > MaxJsonBytes) return null;
            using (var reader = new StreamReader(stream, Encoding.UTF8, true, 4096, true))
                return reader.ReadToEnd();
        }

        private static bool ReadExactly(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0) return false;
                offset += read;
            }
            return true;
        }

        private static bool HasKey(string json, string key)
        {
            string token = "\"" + key + "\"";
            int index = 0;
            while ((index = json.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
            {
                int next = index + token.Length;
                while (next < json.Length && char.IsWhiteSpace(json[next])) next++;
                if (next < json.Length && json[next] == ':') return true;
                index = next;
            }
            return false;
        }
    }
}
