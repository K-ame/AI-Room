using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace AIRoom.Packaging
{
    // A stored entry has no compression overhead. Some runtimes cap its stream
    // at Length, so counting decompressed bytes alone misses an oversized record.
    // netstandard2.1 exposes the resolved sizes but not the compression method.
    internal static class ZipStoredSizes
    {
        public static void Validate(Stream stream, IReadOnlyList<ZipArchiveEntry> entries)
        {
            bool needsCheck = false;
            foreach (var entry in entries)
                if (entry.CompressedLength != entry.Length) { needsCheck = true; break; }
            if (!needsCheck) return;

            long original = stream.Position;
            try
            {
                using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
                stream.Position = DirectoryOffset(reader);
                foreach (var entry in entries)
                {
                    // Central directory file header (APPNOTE 4.3.12). ZipArchive
                    // enumerates this directory in order and resolves ZIP64 sizes.
                    if (reader.ReadUInt32() != 0x02014b50) throw new InvalidDataException("Invalid ZIP directory.");
                    stream.Seek(4, SeekOrigin.Current);
                    ushort flags = reader.ReadUInt16();
                    ushort method = reader.ReadUInt16();
                    if (method == 0 && (flags & 1) == 0 && entry.CompressedLength != entry.Length)
                        throw new InvalidDataException("Stored entry sizes disagree: " + entry.FullName);
                    stream.Seek(16, SeekOrigin.Current);
                    int variable = reader.ReadUInt16() + reader.ReadUInt16() + reader.ReadUInt16();
                    stream.Seek(12 + variable, SeekOrigin.Current);
                }
            }
            finally { stream.Position = original; }
        }

        private static long DirectoryOffset(BinaryReader reader)
        {
            const int endSize = 22;
            Stream stream = reader.BaseStream;
            int count = (int)Math.Min(stream.Length, endSize + ushort.MaxValue);
            long start = stream.Length - count;
            stream.Position = start;
            var tail = reader.ReadBytes(count);
            for (int i = tail.Length - endSize; i >= 0; i--)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) != 0x06054b50 ||
                    i + endSize + BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20)) != tail.Length)
                    continue;
                uint offset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 16));
                if (offset != uint.MaxValue) return offset;

                // ZIP64 locator immediately before EOCD, directory offset at +48.
                stream.Position = start + i - 20;
                if (reader.ReadUInt32() != 0x07064b50) break;
                reader.ReadUInt32();
                long record = reader.ReadInt64();
                if (record < 0 || record > start + i - 20 - 56) break;
                stream.Position = record;
                if (reader.ReadUInt32() != 0x06064b50) break;
                stream.Position = record + 48;
                return reader.ReadInt64();
            }
            throw new InvalidDataException("Missing ZIP directory end.");
        }
    }
}
