using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace AIRoom.Unity
{
    /// <summary>
    /// Writes BGRA32 frames into the shell-owned shared memory map (ADR-0023). Three slots plus a
    /// named mutex keep the writer from tearing the frame the shell is copying.
    /// </summary>
    public sealed class SharedFrameWriter : IDisposable
    {
        public const int Magic = 0x41495256; // "AIRV"
        public const int Version = 1;
        public const int HeaderBytes = 64;
        public const int SlotHeaderBytes = 64;
        public const int SlotCount = 3;

        private readonly MemoryMappedFile _file;
        private readonly MemoryMappedViewStream _stream;
        private readonly Mutex _mutex;
        private readonly int _maxWidth;
        private readonly int _maxHeight;
        private readonly long _slotStride;
        private readonly byte[] _numbers = new byte[8];

        private long _sequence;
        private int _latestSlot = -1;
        private bool _disposed;

        public SharedFrameWriter(string name, int maxWidth, int maxHeight)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("frame map name is required");
            if (maxWidth <= 0 || maxHeight <= 0) throw new ArgumentOutOfRangeException("maxWidth");
            _maxWidth = maxWidth;
            _maxHeight = maxHeight;
            _slotStride = SlotHeaderBytes + (long)maxWidth * maxHeight * 4;

            _file = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite);
            _stream = _file.CreateViewStream(0, HeaderBytes + SlotCount * _slotStride, MemoryMappedFileAccess.ReadWrite);
            _mutex = new Mutex(false, name + ".lock");
            WriteHeader();
        }

        public long Sequence
        {
            get { return Interlocked.Read(ref _sequence); }
        }

        public int MaxWidth
        {
            get { return _maxWidth; }
        }

        public int MaxHeight
        {
            get { return _maxHeight; }
        }

        /// <summary>Copies one frame; returns false when the size is invalid or the mutex is busy.</summary>
        public bool Write(byte[] pixels, int width, int height)
        {
            if (_disposed || pixels == null) return false;
            if (width <= 0 || height <= 0 || width > _maxWidth || height > _maxHeight) return false;
            int rowBytes = width * 4;
            int length = rowBytes * height;
            if (pixels.Length < length) return false;

            bool acquired = false;
            try
            {
                acquired = _mutex.WaitOne(100);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }
            if (!acquired) return false;

            try
            {
                long next = _sequence + 1;
                int slot = (int)(next % SlotCount);
                long slotOffset = HeaderBytes + slot * _slotStride;
                long pixelOffset = slotOffset + SlotHeaderBytes;

                _stream.Position = pixelOffset;
                _stream.Write(pixels, 0, length);

                WriteInt64(slotOffset, next);
                WriteInt32(slotOffset + 8, width);
                WriteInt32(slotOffset + 12, height);
                WriteInt32(slotOffset + 16, rowBytes);
                WriteInt64(slotOffset + 24, DateTime.UtcNow.Ticks);

                _sequence = next;
                _latestSlot = slot;
                WriteInt64(24, _sequence);
                WriteInt32(32, _latestSlot);
                return true;
            }
            finally
            {
                _mutex.ReleaseMutex();
            }
        }

        private void WriteHeader()
        {
            WriteInt32(0, Magic);
            WriteInt32(4, Version);
            WriteInt32(8, SlotCount);
            WriteInt32(12, _maxWidth);
            WriteInt32(16, _maxHeight);
            WriteInt64(24, 0);
            WriteInt32(32, -1);
        }

        private void WriteInt32(long offset, int value)
        {
            _numbers[0] = (byte)value;
            _numbers[1] = (byte)(value >> 8);
            _numbers[2] = (byte)(value >> 16);
            _numbers[3] = (byte)(value >> 24);
            _stream.Position = offset;
            _stream.Write(_numbers, 0, 4);
        }

        private void WriteInt64(long offset, long value)
        {
            _numbers[0] = (byte)value;
            _numbers[1] = (byte)(value >> 8);
            _numbers[2] = (byte)(value >> 16);
            _numbers[3] = (byte)(value >> 24);
            _numbers[4] = (byte)(value >> 32);
            _numbers[5] = (byte)(value >> 40);
            _numbers[6] = (byte)(value >> 48);
            _numbers[7] = (byte)(value >> 56);
            _stream.Position = offset;
            _stream.Write(_numbers, 0, 8);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _stream.Dispose(); } catch (Exception) { }
            try { _mutex.Dispose(); } catch (Exception) { }
            try { _file.Dispose(); } catch (Exception) { }
        }
    }
}
