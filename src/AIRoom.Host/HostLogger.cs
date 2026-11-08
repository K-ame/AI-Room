using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AIRoom.Host
{
    /// <summary>
    /// Rolling English file log (docs/spec/operations.md section 2): one file per day, at most
    /// 5 MiB each, five files kept. When the log directory cannot be written the logger degrades
    /// to standard error and prints the reason once. Callers never pass tokens, headers or bodies.
    /// </summary>
    internal sealed class HostLogger : IDisposable
    {
        public const long DefaultMaxFileBytes = 5L * 1024 * 1024;
        public const int DefaultKeep = 5;

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private readonly string _directory;
        private readonly TextWriter _error;
        private readonly long _maxFileBytes;
        private readonly int _keep;
        private readonly object _sync = new object();
        private readonly bool _debug;
        private StreamWriter _writer;
        private string _openFile;
        private bool _fileUnavailable;
        private bool _disposed;

        public HostLogger(string directory, string level, TextWriter error = null,
            long maxFileBytes = DefaultMaxFileBytes, int keep = DefaultKeep)
        {
            _directory = directory;
            _error = error ?? Console.Error;
            _maxFileBytes = maxFileBytes > 0 ? maxFileBytes : DefaultMaxFileBytes;
            _keep = keep > 0 ? keep : DefaultKeep;
            _debug = string.Equals(level, "debug", StringComparison.OrdinalIgnoreCase);
        }

        public string Directory
        {
            get { return _directory; }
        }

        public bool DebugEnabled
        {
            get { return _debug; }
        }

        public void Info(string message)
        {
            Write("INFO", message);
        }

        public void Debug(string message)
        {
            if (_debug) Write("DEBUG", message);
        }

        public void Warn(string message)
        {
            Write("WARN", message);
        }

        public void Error(string message)
        {
            Write("ERROR", message);
        }

        private void Write(string level, string message)
        {
            var line = DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture)
                + " " + level + " " + Flatten(message);
            lock (_sync)
            {
                if (_disposed) return;
                if (!_fileUnavailable)
                {
                    try
                    {
                        Append(line);
                        return;
                    }
                    catch (DirectoryNotFoundException ex)
                    {
                        _fileUnavailable = true;
                        TryWriteError("airoom-host: warning: cannot write the log file: " + ex.GetType().Name
                            + "; logging to standard error only");
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        _fileUnavailable = true;
                        TryWriteError("airoom-host: warning: cannot write the log file: " + ex.GetType().Name
                            + "; logging to standard error only");
                    }
                    catch (IOException)
                    {
                        // A transient sharing conflict must not disable the log for the session.
                        TryWriteError(line);
                        return;
                    }
                }

                TryWriteError(line);
            }
        }

        private void Append(string line)
        {
            System.IO.Directory.CreateDirectory(_directory);
            var file = Path.Combine(_directory, "host-" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log");

            if (_writer != null && !string.Equals(_openFile, file, StringComparison.OrdinalIgnoreCase))
                CloseWriter();

            if (_writer != null && _writer.BaseStream.Length >= _maxFileBytes)
            {
                CloseWriter();
                Rotate(file);
            }

            if (_writer == null) OpenWriter(file);
            _writer.WriteLine(line);
            _writer.Flush();
            Trim();
        }

        private void OpenWriter(string file)
        {
            var stream = new FileStream(file, FileMode.Append, FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete);
            _writer = new StreamWriter(stream, Utf8);
            _openFile = file;
        }

        private void CloseWriter()
        {
            if (_writer == null) return;
            try { _writer.Dispose(); } catch (Exception) { }
            _writer = null;
            _openFile = null;
        }

        private void Rotate(string file)
        {
            var stem = Path.Combine(_directory,
                Path.GetFileNameWithoutExtension(file));
            for (int index = 1; index < 1000; index++)
            {
                var rotated = stem + "-" + index.ToString(CultureInfo.InvariantCulture) + ".log";
                if (File.Exists(rotated)) continue;
                File.Move(file, rotated);
                return;
            }

            // An absurd number of same-day rotations: drop the current file instead of growing forever.
            File.Delete(file);
        }

        private void Trim()
        {
            try
            {
                var files = new DirectoryInfo(_directory).GetFiles("host-*.log")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Skip(_keep)
                    .ToList();
                foreach (var file in files) file.Delete();
            }
            catch (Exception)
            {
                // Retention is best effort; a failed delete must never take the host down.
            }
        }

        private void TryWriteError(string text)
        {
            try { _error.WriteLine(text); } catch (Exception) { }
        }

        private static string Flatten(string message)
        {
            if (string.IsNullOrEmpty(message)) return string.Empty;
            return message.Replace("\r", " ").Replace("\n", " ");
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                CloseWriter();
            }
        }
    }
}
