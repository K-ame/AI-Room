using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace AIRoom.Host
{
    /// <summary>Another live host already holds the lock for this data directory (operations section 7).</summary>
    internal sealed class HostAlreadyRunningException : Exception
    {
        public HostAlreadyRunningException(string message) : base(message) { }
    }

    /// <summary>
    /// One host per data directory (R-OPS-6..10). The lock file records the PID, process start
    /// time and room id; a stale file is taken over, a live owner makes the newcomer wait two
    /// seconds and then give up with exit code 3.
    /// </summary>
    internal sealed class HostLock : IDisposable
    {
        private static readonly TimeSpan MaxStartTimeSkew = TimeSpan.FromSeconds(2);
        private readonly string _path;
        private readonly int _pid;
        private bool _held;

        private HostLock(string path, int pid, bool tookOverStale)
        {
            _path = path;
            _pid = pid;
            TookOverStale = tookOverStale;
            _held = true;
        }

        /// <summary>True when the previous run ended without releasing the lock (or with a dead process).</summary>
        public bool TookOverStale { get; private set; }

        public static HostLock Acquire(string path, string roomId, TimeSpan wait)
        {
            var deadline = DateTime.UtcNow + wait;
            var tookOverStale = false;
            while (true)
            {
                try
                {
                    WriteNew(path, roomId);
                    return new HostLock(path, Environment.ProcessId, tookOverStale);
                }
                catch (IOException) when (File.Exists(path))
                {
                    var record = TryRead(path);
                    if (record != null && IsAlive(record))
                    {
                        if (DateTime.UtcNow >= deadline)
                            throw new HostAlreadyRunningException(
                                "another instance is already running for " + Path.GetDirectoryName(path));
                        Thread.Sleep(150);
                        continue;
                    }

                    tookOverStale = true;
                    try { File.Delete(path); }
                    catch (IOException) { Thread.Sleep(50); }

                    if (DateTime.UtcNow >= deadline)
                        throw new HostAlreadyRunningException(
                            "another instance is already running for " + Path.GetDirectoryName(path));
                }
            }
        }

        private static void WriteNew(string path, string roomId)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory)) System.IO.Directory.CreateDirectory(directory);

            var process = Process.GetCurrentProcess();
            var record = new LockRecord
            {
                Pid = process.Id,
                StartTicks = process.StartTime.ToUniversalTime().Ticks,
                Started = DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
                Room = roomId
            };

            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                writer.Write(JsonSerializer.Serialize(record, AirJson.Compact));
        }

        private static LockRecord TryRead(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return JsonSerializer.Deserialize<LockRecord>(reader.ReadToEnd(), AirJson.Compact);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool IsAlive(LockRecord record)
        {
            if (record == null || record.Pid <= 0) return false;
            try
            {
                using (var process = Process.GetProcessById(record.Pid))
                {
                    if (process.HasExited) return false;
                    try
                    {
                        var started = process.StartTime.ToUniversalTime().Ticks;
                        return Math.Abs(started - record.StartTicks) <= MaxStartTimeSkew.Ticks;
                    }
                    catch (Exception)
                    {
                        // The process exists but its start time is not readable (access denied);
                        // treat it as live rather than risk two hosts on one directory.
                        return true;
                    }
                }
            }
            catch (ArgumentException)
            {
                return false; // no process with that id
            }
        }

        public void Dispose()
        {
            if (!_held) return;
            _held = false;
            try
            {
                var record = TryRead(_path);
                if (record == null || record.Pid == _pid) File.Delete(_path);
            }
            catch (Exception)
            {
                // A lock we cannot remove is handled by the next start as a stale lock.
            }
        }

        private sealed class LockRecord
        {
            public int Pid { get; set; }
            public long StartTicks { get; set; }
            public string Started { get; set; }
            public string Room { get; set; }
        }
    }
}
