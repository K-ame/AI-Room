using System;
using System.IO;
using System.Text;

namespace AIRoom.Packaging
{
    /// <summary>
    /// Extracts the JSON chunk of a GLB container (glTF 2.0 binary). Shared by the VRM license reader and
    /// the animation scanner; only the JSON chunk is ever read, binary accessors stay untouched.
    /// </summary>
    internal static class GlbJson
    {
        private const uint GlbMagic = 0x46546C67; // "glTF" little-endian
        private const uint JsonChunkType = 0x4E4F534A; // "JSON" little-endian
        private const int HeaderBytes = 20;

        public static bool HasGlbMagic(byte[] bytes)
        {
            return bytes != null && bytes.Length >= 4 && ReadUInt32(bytes, 0) == GlbMagic;
        }

        /// <summary>True when the bytes are a structurally valid GLB whose first chunk is JSON.</summary>
        public static bool TryExtract(byte[] bytes, out string json)
        {
            json = null;
            if (bytes == null || bytes.Length < HeaderBytes) return false;
            if (ReadUInt32(bytes, 0) != GlbMagic || ReadUInt32(bytes, 4) != 2) return false;

            uint totalLength = ReadUInt32(bytes, 8);
            uint chunkLength = ReadUInt32(bytes, 12);
            uint chunkType = ReadUInt32(bytes, 16);
            if (chunkType != JsonChunkType) return false;
            if (totalLength < HeaderBytes || totalLength > bytes.Length || chunkLength > totalLength - HeaderBytes) return false;
            if ((long)HeaderBytes + chunkLength > bytes.Length) return false;

            json = Encoding.UTF8.GetString(bytes, HeaderBytes, (int)chunkLength);
            return true;
        }

        /// <summary>Read just the first chunk, bounding allocations even for non-seekable input.</summary>
        public static bool TryExtract(Stream stream, out string json, out long remaining)
        {
            json = null;
            remaining = 0;
            if (stream == null || !stream.CanRead) return false;
            const int maxJsonBytes = 16 * 1024 * 1024;
            long available = stream.CanSeek ? stream.Length - stream.Position : long.MaxValue;
            var header = new byte[HeaderBytes];
            if (!ReadExactly(stream, header) || !HasGlbMagic(header) || ReadUInt32(header, 4) != 2 ||
                ReadUInt32(header, 16) != JsonChunkType) return false;
            uint totalLength = ReadUInt32(header, 8);
            uint chunkLength = ReadUInt32(header, 12);
            if (totalLength < HeaderBytes || totalLength > available ||
                chunkLength > totalLength - HeaderBytes || chunkLength > maxJsonBytes) return false;
            var bytes = new byte[chunkLength];
            if (!ReadExactly(stream, bytes)) return false;
            remaining = totalLength - HeaderBytes - chunkLength;
            json = new UTF8Encoding(false, true).GetString(bytes);
            return true;
        }

        internal static bool ReadExactly(Stream stream, byte[] bytes)
        {
            int offset = 0;
            while (offset < bytes.Length)
            {
                int count = stream.Read(bytes, offset, bytes.Length - offset);
                if (count == 0) return false;
                offset += count;
            }
            return true;
        }

        public static uint ReadUInt32(byte[] bytes, int offset)
        {
            return (uint)(bytes[offset] | (bytes[offset + 1] << 8) |
                          (bytes[offset + 2] << 16) | (bytes[offset + 3] << 24));
        }
    }
}
