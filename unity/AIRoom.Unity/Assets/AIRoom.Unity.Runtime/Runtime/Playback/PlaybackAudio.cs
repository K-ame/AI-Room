using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AIRoom.Core;
using AIRoom.Presentation;
using UnityEngine;
using UnityEngine.Networking;

namespace AIRoom.Unity
{
    /// <summary>
    /// Plays the audio a room declares (audio.md, ADR-0011). Which cue fires when is decided by the
    /// pure <see cref="RuntimeAudioDirector"/>; this component only decodes files, fades ambient tracks
    /// and mixes one-shots. M1 is 2D: spatialBlend stays 0 even when a performance asks for spatial.
    /// </summary>
    public sealed class PlaybackAudio : MonoBehaviour
    {
        private const string VolumeKey = "airoom.audio.volume";
        private const string MutedKey = "airoom.audio.muted";

        private sealed class AmbientVoice
        {
            public AudioSource Source;
            public float Volume;
            public float FadeSeconds;
            public bool Paused;
        }

        private readonly Dictionary<string, AudioClip> _clips =
            new Dictionary<string, AudioClip>(StringComparer.Ordinal);
        private readonly HashSet<string> _failed = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<AmbientVoice> _ambient = new List<AmbientVoice>();
        private readonly List<AudioSource> _loops = new List<AudioSource>();
        private readonly List<AudioCue> _cues = new List<AudioCue>();

        private RoomDefinition _room;
        private RuntimeAudioDirector _director;
        private string _packageDirectory;
        private AudioSource _oneShot;
        private bool _paused;
        private float _masterVolume = 1f;
        private bool _muted;
        private bool _shutdown;
        private bool _ambientEnabled = true;
        private float _ambientVolume = 1f;
        private bool _effectsEnabled = true;
        private float _effectsVolume = 1f;

        public float MasterVolume { get { return _masterVolume; } }
        public bool Muted { get { return _muted; } }
        public bool HasAudio { get { return _clips.Count > 0; } }

        public string StatusLabel
        {
            get
            {
                if (!HasAudio) return PlayerText.T("player.audio.none");
                if (_muted) return PlayerText.T("player.audio.muted");
                return PlayerText.F("player.audio.volume", ("percent", Mathf.RoundToInt(_masterVolume * 100f)));
            }
        }

        public static PlaybackAudio Create(Transform parent, string packageDirectory, RoomDefinition room)
        {
            var go = new GameObject("PlaybackAudio");
            go.transform.SetParent(parent, false);
            var audio = go.AddComponent<PlaybackAudio>();
            audio.Initialize(packageDirectory, room);
            return audio;
        }

        private void Initialize(string packageDirectory, RoomDefinition room)
        {
            _packageDirectory = packageDirectory;
            _room = room;
            _director = new RuntimeAudioDirector(room);
            _masterVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(VolumeKey, 1f));
            _muted = PlayerPrefs.GetInt(MutedKey, 0) != 0;
            ApplyMasterVolume();

            var oneShot = new GameObject("OneShot");
            oneShot.transform.SetParent(transform, false);
            _oneShot = oneShot.AddComponent<AudioSource>();
            _oneShot.playOnAwake = false;
            _oneShot.spatialBlend = 0f;
        }

        /// <summary>Decodes every declared file once. Failures are logged once and skipped (R-AUD-6).</summary>
        public async Task LoadAsync()
        {
            if (_director == null || string.IsNullOrEmpty(_packageDirectory)) return;

            var paths = new List<string>();
            foreach (var ambient in _director.Ambient)
                AddPath(paths, ambient == null ? null : ambient.File);
            if (_room != null && _room.Audio != null)
            {
                foreach (var effect in _room.Audio.Effects ?? new List<EffectAudioDef>())
                    AddPath(paths, effect == null ? null : effect.File);
                foreach (var performance in _room.Performances ?? new List<PerformanceDef>())
                {
                    if (performance == null || performance.Sounds == null) continue;
                    foreach (var sound in performance.Sounds)
                        AddPath(paths, sound == null ? null : sound.Clip);
                }
            }

            for (int i = 0; i < paths.Count; i++)
            {
                AudioClip clip = await LoadClipAsync(paths[i]);
                if (clip != null) _clips[paths[i]] = clip;
            }

            BuildAmbient();
            Debug.Log("[AIRoom] audio: " + _clips.Count + " clip(s), " + _ambient.Count + " ambient, volume=" +
                      Mathf.RoundToInt(_masterVolume * 100f) + "%" + (_muted ? " (muted)" : ""));
        }

        private static void AddPath(List<string> paths, string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (!paths.Contains(path)) paths.Add(path);
        }

        private void BuildAmbient()
        {
            foreach (var ambient in _director.Ambient)
            {
                if (ambient == null || string.IsNullOrEmpty(ambient.Id)) continue;
                AudioClip clip;
                if (!_clips.TryGetValue(ambient.File ?? string.Empty, out clip)) continue;

                AudioSource source = NewSource("Ambient:" + ambient.Id);
                source.clip = clip;
                source.loop = ambient.Loop != false;
                source.volume = 0f;
                source.Play();
                _ambient.Add(new AmbientVoice
                {
                    Source = source,
                    Volume = Mathf.Clamp01((float)(ambient.Volume ?? 0.5)),
                    FadeSeconds = Mathf.Max(0, ambient.FadeMs ?? 500) / 1000f
                });
            }
        }

        private AudioSource NewSource(string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var source = go.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0f;
            return source;
        }

        private Task<AudioClip> LoadClipAsync(string relative)
        {
            var completion = new TaskCompletionSource<AudioClip>();
            StartCoroutine(LoadClipRoutine(relative, completion));
            return completion.Task;
        }

        private IEnumerator LoadClipRoutine(string relative, TaskCompletionSource<AudioClip> completion)
        {
            string fullPath;
            string error;
            if (!TryResolve(relative, out fullPath, out error))
            {
                WarnOnce(relative, error);
                completion.TrySetResult(null);
                yield break;
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(fullPath);
            }
            catch (Exception ex)
            {
                WarnOnce(relative, ex.Message);
                completion.TrySetResult(null);
                yield break;
            }

            int sampleRate;
            if (!AudioFileProbe.TryRead(bytes, out sampleRate, out error))
            {
                WarnOnce(relative, error);
                completion.TrySetResult(null);
                yield break;
            }

            AudioType type = Path.GetExtension(fullPath).Equals(".ogg", StringComparison.OrdinalIgnoreCase)
                ? AudioType.OGGVORBIS
                : AudioType.WAV;
            using (var request = UnityWebRequestMultimedia.GetAudioClip(new Uri(fullPath).AbsoluteUri, type))
            {
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    WarnOnce(relative, request.error);
                    completion.TrySetResult(null);
                    yield break;
                }

                AudioClip clip = DownloadHandlerAudioClip.GetContent(request);
                if (clip == null)
                {
                    WarnOnce(relative, "the decoder returned no clip");
                    completion.TrySetResult(null);
                    yield break;
                }
                clip.name = Path.GetFileName(fullPath);
                completion.TrySetResult(clip);
            }
        }

        private bool TryResolve(string relative, out string fullPath, out string error)
        {
            fullPath = null;
            error = null;
            if (!ScenePaths.IsSafeAudio(relative))
            {
                error = "not a package audio path: " + relative;
                return false;
            }

            try
            {
                string root = Path.GetFullPath(_packageDirectory);
                fullPath = Path.GetFullPath(Path.Combine(root,
                    relative.Replace('/', Path.DirectorySeparatorChar)));
                string prefix = root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                    ? root
                    : root + Path.DirectorySeparatorChar;
                if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    error = "path escapes the package: " + relative;
                    fullPath = null;
                    return false;
                }
                if (!File.Exists(fullPath))
                {
                    error = "file is missing: " + relative;
                    fullPath = null;
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                fullPath = null;
                return false;
            }
        }

        private void WarnOnce(string path, string reason)
        {
            if (!_failed.Add(path ?? string.Empty)) return;
            Debug.LogWarning("[AIRoom] audio: skipping " + path + " (" + reason + ")");
        }

        /// <summary>Called from the snapshot loop; discards cues while paused but keeps phase state current.</summary>
        public void Observe(WorldSnapshot snapshot, DateTime now)
        {
            if (_director == null) return;
            _cues.Clear();
            _director.Observe(snapshot, now, _cues);
            if (_director.SegmentChanged) StopLoops();
            PlayCues();
        }

        /// <summary>Advances micro phases; a paused player drops the cues without replaying them later.</summary>
        public void Tick(DateTime now)
        {
            if (_director == null) return;
            _cues.Clear();
            _director.Tick(now, _cues);
            PlayCues();
        }

        private void PlayCues()
        {
            if (_paused || !_effectsEnabled) return;
            for (int i = 0; i < _cues.Count; i++)
            {
                AudioCue cue = _cues[i];
                AudioClip clip;
                if (!_clips.TryGetValue(cue.Clip ?? string.Empty, out clip))
                {
                    WarnOnce(cue.Clip, "clip was not loaded");
                    continue;
                }

                Debug.Log("[AIRoom] audio cue " + (cue.Source ?? "cue") + " -> " + cue.Clip);
                if (cue.Loop)
                {
                    PlayLoop(cue, clip);
                }
                else
                {
                    _oneShot.PlayOneShot(clip, Mathf.Clamp01((float)cue.Volume * _effectsVolume));
                }
            }
        }

        /// <summary>A looping cue ends at the next segment boundary; looping ambience is separate.</summary>
        private void PlayLoop(AudioCue cue, AudioClip clip)
        {
            AudioSource source = NewSource("Loop:" + (cue.Source ?? "cue"));
            source.clip = clip;
            source.loop = true;
            source.volume = Mathf.Clamp01((float)cue.Volume * _effectsVolume);
            source.Play();
            _loops.Add(source);
        }

        private void StopLoops()
        {
            for (int i = 0; i < _loops.Count; i++)
            {
                AudioSource source = _loops[i];
                if (source == null) continue;
                source.Stop();
                Destroy(source.gameObject);
            }
            _loops.Clear();
        }

        public void SetPaused(bool paused)
        {
            if (_paused == paused) return;
            _paused = paused;
            if (_oneShot != null)
            {
                if (paused) _oneShot.Pause();
                else _oneShot.UnPause();
            }
            if (paused) StopLoops();
        }

        /// <summary>
        /// Applies the runtime master volume and mute (settings.md section 6). The values still mirror
        /// PlayerPrefs so a player started without the shell keeps its last audio state.
        /// </summary>
        public void ApplyMaster(float volume, bool muted)
        {
            _masterVolume = Mathf.Clamp01(volume);
            _muted = muted;
            PlayerPrefs.SetFloat(VolumeKey, _masterVolume);
            PlayerPrefs.SetInt(MutedKey, _muted ? 1 : 0);
            PlayerPrefs.Save();
            ApplyMasterVolume();
        }

        /// <summary>
        /// Applies the author's audio bindings. Ambient and effect volumes are multipliers on the
        /// per-entry volume; the master volume multiplies on top of them (settings.md section 7.4).
        /// </summary>
        public void SetAuthorMix(bool ambientEnabled, float ambientVolume, bool effectsEnabled, float effectsVolume)
        {
            _ambientEnabled = ambientEnabled;
            _ambientVolume = Mathf.Clamp01(ambientVolume);
            _effectsEnabled = effectsEnabled;
            _effectsVolume = Mathf.Clamp01(effectsVolume);
            if (!_ambientEnabled) ForEachAmbient(voice => voice.Source.volume = 0f);
        }

        public void ToggleMuted()
        {
            ApplyMaster(_masterVolume, !_muted);
        }

        /// <summary>Steps the master volume; raising it also clears mute so the change is audible.</summary>
        public void AdjustMasterVolume(float delta)
        {
            float volume = Mathf.Clamp01(_masterVolume + delta);
            bool muted = _muted && delta <= 0f;
            ApplyMaster(volume, muted);
        }

        private void ForEachAmbient(Action<AmbientVoice> action)
        {
            for (int i = 0; i < _ambient.Count; i++)
            {
                AmbientVoice voice = _ambient[i];
                if (voice.Source != null) action(voice);
            }
        }

        private void ApplyMasterVolume()
        {
            AudioListener.volume = _muted ? 0f : _masterVolume;
        }

        private void Update()
        {
            if (_ambient.Count == 0) return;
            float delta = Time.unscaledDeltaTime;
            for (int i = 0; i < _ambient.Count; i++)
            {
                AmbientVoice voice = _ambient[i];
                if (voice.Source == null) continue;

                bool silent = _paused || !_ambientEnabled;
                float target = silent ? 0f : voice.Volume * _ambientVolume;
                if (!silent && voice.Paused)
                {
                    voice.Source.UnPause();
                    voice.Paused = false;
                }

                voice.Source.volume = voice.FadeSeconds <= 0f
                    ? target
                    : Mathf.MoveTowards(voice.Source.volume, target, delta / voice.FadeSeconds);

                if (silent && !voice.Paused && voice.Source.volume <= 0.0001f)
                {
                    if (voice.Source.isPlaying) voice.Source.Pause();
                    voice.Paused = true;
                }
            }
        }

        private void OnDestroy()
        {
            Shutdown();
        }

        /// <summary>Stops everything and releases decoded clips; safe to call before the root is destroyed.</summary>
        public void Shutdown()
        {
            if (_shutdown) return;
            _shutdown = true;
            StopLoops();
            for (int i = 0; i < _ambient.Count; i++)
                if (_ambient[i].Source != null) _ambient[i].Source.Stop();
            _ambient.Clear();

            foreach (AudioClip clip in _clips.Values)
                if (clip != null) Destroy(clip);
            _clips.Clear();
            _director = null;

            // Leave the editor/listener at a neutral volume if the player is torn down while muted.
            AudioListener.volume = 1f;
        }
    }
}
