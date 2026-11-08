using System;

namespace AIRoom.Presentation
{
    /// <summary>
    /// Reads the container header of a package audio file before the player decodes it. The package
    /// validator checks the manifest, extension and size; only the player can check the bytes
    /// (audio.md section 5, R-AUD-3): Vorbis-only Ogg and uncompressed PCM WAV at 44.1 or 48 kHz.
    /// Pure, so the rules stay testable without Unity.
    /// </summary>
    public static class AudioFileProbe
    {
        public static bool TryRead(byte[] data, out int sampleRate, out string error)
        {
            sampleRate = 0;
            error = null;
            if (data == null || data.Length < 12)
            {
                error = "file is too short to be audio";
                return false;
            }

            if (IsOgg(data))
                return TryReadOgg(data, out sampleRate, out error);
            if (IsWave(data))
                return TryReadWave(data, out sampleRate, out error);

            error = "only Vorbis Ogg and uncompressed PCM WAV are supported";
            return false;
        }

        private static bool IsOgg(byte[] data)
        {
            return data[0] == (byte)'O' && data[1] == (byte)'g' && data[2] == (byte)'g' && data[3] == (byte)'S';
        }

        private static bool IsWave(byte[] data)
        {
            return data[0] == (byte)'R' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'F'
                && data[8] == (byte)'W' && data[9] == (byte)'A' && data[10] == (byte)'V' && data[11] == (byte)'E';
        }

        /// <summary>
        /// First Ogg page, first packet: the Vorbis identification header. Opus, Speex and Theora all
        /// fail the packet check; a chained Ogg whose first stream is not Vorbis is rejected too.
        /// </summary>
        private static bool TryReadOgg(byte[] data, out int sampleRate, out string error)
        {
            sampleRate = 0;
            error = null;
            if (data.Length < 28)
            {
                error = "Ogg page is truncated";
                return false;
            }
            if (data[4] != 0)
            {
                error = "unsupported Ogg stream version";
                return false;
            }

            int segments = data[26];
            int payload = 27 + segments;
            if (payload + 16 > data.Length)
            {
                error = "Ogg identification header is truncated";
                return false;
            }
            if (data[payload] != 1 ||
                data[payload + 1] != (byte)'v' || data[payload + 2] != (byte)'o' ||
                data[payload + 3] != (byte)'r' || data[payload + 4] != (byte)'b' ||
                data[payload + 5] != (byte)'i' || data[payload + 6] != (byte)'s')
            {
                error = "Ogg stream is not Vorbis";
                return false;
            }

            // 1 type + "vorbis" + 4 version + 1 channels, then the sample rate.
            sampleRate = ReadInt32(data, payload + 12);
            return CheckSampleRate(sampleRate, out error);
        }

        /// <summary>Walks RIFF chunks to the fmt chunk; only format 1 (integer PCM) is accepted.</summary>
        private static bool TryReadWave(byte[] data, out int sampleRate, out string error)
        {
            sampleRate = 0;
            error = null;
            int offset = 12;
            while (offset + 8 <= data.Length)
            {
                int size = ReadInt32(data, offset + 4);
                int payload = offset + 8;
                if (size < 0) size = 0;

                if (data[offset] == (byte)'f' && data[offset + 1] == (byte)'m' &&
                    data[offset + 2] == (byte)'t' && data[offset + 3] == (byte)' ')
                {
                    if (size < 16 || payload + 16 > data.Length)
                    {
                        error = "WAV fmt chunk is truncated";
                        return false;
                    }
                    int format = ReadUInt16(data, payload);
                    if (format != 1)
                    {
                        error = "WAV must be uncompressed PCM";
                        return false;
                    }
                    sampleRate = ReadInt32(data, payload + 4);
                    return CheckSampleRate(sampleRate, out error);
                }

                int advance = payload + size + (size & 1);
                if (advance <= offset) break;
                offset = advance;
            }

            error = "WAV has no fmt chunk";
            return false;
        }

        private static bool CheckSampleRate(int sampleRate, out string error)
        {
            error = null;
            if (sampleRate == 44100 || sampleRate == 48000) return true;
            error = "sample rate must be 44100 or 48000 Hz, was " + sampleRate;
            return false;
        }

        private static int ReadInt32(byte[] data, int offset)
        {
            return data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24);
        }

        private static int ReadUInt16(byte[] data, int offset)
        {
            return data[offset] | (data[offset + 1] << 8);
        }
    }
}
