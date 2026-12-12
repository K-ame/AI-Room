using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIRoom.Core;

namespace AIRoom.Host
{
    /// <summary>Single owner of the experimental world. A clock sample, all due
    /// contacts, one optional command and its durable write share one lock.
    /// No reference to the mutable World or a listener escapes this class.</summary>
    internal sealed class StudioSession
    {
        private sealed class Stored
        {
            public string Binding { get; set; }
            public StudioCheckpoint State { get; set; }
            public string Checksum { get; set; }
        }

        internal static readonly JsonSerializerOptions Strict = new JsonSerializerOptions(AirJson.Compact)
        {
            AllowDuplicateProperties = false,
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        private readonly object _gate = new object();
        private readonly IClock _source;
        private readonly ManualClock _clock;
        private readonly World _world;
        private readonly string _path;
        private readonly string _binding;
        private long _saved = -1;
        private DateTime _savedAt;
        private bool _blocked;

        public StudioSession(HostOptions options, RoomDefinition room, WorldConfig config,
            IClock source, string directory)
        {
            if (!string.IsNullOrEmpty(options.StatePath) || options.MockAgent || options.View ||
                !string.IsNullOrEmpty(options.WakeCommand) || !string.IsNullOrEmpty(options.WebhookCommand) ||
                !string.IsNullOrEmpty(options.WebhookUrl))
                throw new ArgumentException("Studio cannot use legacy state, demo, viewer, wake or webhook options.");
            _source = source;
            _clock = new ManualClock(source.Now);
            _path = options.Persist ? Path.Combine(directory, "studio", "checkpoint.json") : null;
            try
            {
                var scene = JsonSerializer.Deserialize<SceneDefinition>(
                    File.ReadAllText(options.StudioScene), AirJson.Compact);
                _binding = Hash(new { room, scene });
                if (_path != null && File.Exists(_path))
                {
                    var saved = JsonSerializer.Deserialize<Stored>(File.ReadAllBytes(_path), Strict);
                    if (saved == null || saved.Binding != _binding || saved.Checksum != Hash(saved.State))
                        throw new ArgumentException("Studio checkpoint is damaged or belongs to another scene.");
                    _world = World.RestoreStudio(room, scene, saved.State, _clock, config);
                }
                else
                    _world = World.CreateStudio(room, scene, Guid.NewGuid().ToString("N"), _clock, config);
                Persist();
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new ArgumentException("Could not open studio scene or checkpoint.", ex);
            }
        }

        private static string Hash<T>(T value) =>
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, AirJson.Compact)));

        public StudioObservation Observe() => Run(() => _world.ObserveStudio());
        public StudioReceipt Decide(StudioRequest request) => Run(() => _world.DecideStudio(request));
        public void Tick() => Run<object>(() => null);

        private T Run<T>(Func<T> operation)
        {
            lock (_gate)
            {
                if (_blocked) throw new StudioUnavailableException();
                try
                {
                    var now = _source.Now;
                    if (now > _clock.Now) _clock.Now = now;
                    _world.Tick();
                    var result = operation();
                    if (_path != null)
                    {
                        var observation = _world.ObserveStudio();
                        if (observation.Revision != _saved ||
                            (observation.Goal != null && (_clock.Now - _savedAt).TotalSeconds >= 30))
                            Persist();
                    }
                    return result;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
                {
                    // No later read may publish a candidate that failed to commit.
                    _blocked = true;
                    throw new StudioUnavailableException();
                }
            }
        }

        private void Persist()
        {
            if (_path == null) return;
            var state = _world.ExportStudioCheckpoint();
            var stored = new Stored { State = state, Checksum = Hash(state), Binding = _binding };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(stored, AirJson.Compact);
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            string temp = _path + ".tmp";
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
                output.Flush(true);
            }
            File.Move(temp, _path, true);
            _saved = state.Revision;
            _savedAt = _clock.Now;
        }

        public void Close()
        {
            lock (_gate)
            {
                if (_blocked) return;
                _blocked = true;
                var now = _source.Now;
                if (now > _clock.Now) _clock.Now = now;
                Persist();
            }
        }
    }

    internal sealed class StudioUnavailableException : Exception
    {
        public StudioUnavailableException() : base("Studio suspended. Check storage and restart the host.") { }
    }
}
