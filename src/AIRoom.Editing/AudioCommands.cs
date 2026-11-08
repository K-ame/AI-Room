using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Editing.Commands
{
    /// <summary>Shared preconditions for the audio commands (audio.md section 4).</summary>
    internal static class AudioEdit
    {
        public const string Folder = "assets/audio/";

        public static string EffectiveWhen(string when)
        {
            return string.IsNullOrEmpty(when) ? AudioWhen.Start : when;
        }

        public static void EnsureFile(string file, IReadOnlyCollection<string> assets)
        {
            if (string.IsNullOrWhiteSpace(file))
                throw new EditException("invalid_argument", "audio 必须指定 file");
            if (!file.StartsWith(Folder, StringComparison.Ordinal) || !ScenePaths.IsSafeAudio(file))
                throw new EditException("invalid_argument",
                    "audio 文件必须是 " + Folder + " 下的 .ogg 或 .wav: " + file);
            if (assets != null && !Contains(assets, file))
                throw new EditException("invalid_argument", "audio 文件不在项目中: " + file);
        }

        public static void EnsureUniqueId(RoomDefinition room, string id, string exceptId)
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new EditException("invalid_argument", "audio 必须带有 id");
            if (!string.Equals(id, exceptId, StringComparison.Ordinal) && Find(room, id) != 0)
                throw new EditException("duplicate_id", "audio id 已存在: " + id);
        }

        public static void EnsureEffect(RoomDefinition room, EffectAudioDef effect, string exceptId)
        {
            if (effect == null) return;
            if (effect.On == null || string.IsNullOrWhiteSpace(effect.On.Object)
                || string.IsNullOrWhiteSpace(effect.On.Verb))
                throw new EditException("invalid_argument", "audio effect 的 on 必须同时给出 object 和 verb");

            var target = FindObject(room, effect.On.Object);
            if (target == null)
                throw new EditException("unknown_target", "audio 的 on.object 不存在: " + effect.On.Object);
            if (!HasAffordance(target, effect.On.Verb))
                throw new EditException("unknown_target",
                    "audio 的 on.verb 在物件上不存在: " + effect.On.Object + "." + effect.On.Verb);

            string when = EffectiveWhen(effect.When);
            if (Array.IndexOf(AudioWhen.All, when) < 0)
                throw new EditException("invalid_argument", "audio effect 的 when 只能是 start 或 finish");

            if (room.Audio == null || room.Audio.Effects == null) return;
            foreach (var other in room.Audio.Effects)
            {
                if (other == null || string.Equals(other.Id, exceptId, StringComparison.Ordinal)) continue;
                if (other.On == null) continue;
                if (string.Equals(other.On.Object, effect.On.Object, StringComparison.Ordinal)
                    && string.Equals(other.On.Verb, effect.On.Verb, StringComparison.Ordinal)
                    && string.Equals(EffectiveWhen(other.When), when, StringComparison.Ordinal))
                    throw new EditException("duplicate_id",
                        "同一 object/verb/when 只能有一条音效: " + effect.On.Object + "." + effect.On.Verb + " " + when);
            }
        }

        public static int FindAmbient(RoomDefinition room, string id)
        {
            if (room.Audio == null || room.Audio.Ambient == null) return -1;
            for (int i = 0; i < room.Audio.Ambient.Count; i++)
                if (room.Audio.Ambient[i] != null && string.Equals(room.Audio.Ambient[i].Id, id, StringComparison.Ordinal))
                    return i;
            return -1;
        }

        public static int FindEffect(RoomDefinition room, string id)
        {
            if (room.Audio == null || room.Audio.Effects == null) return -1;
            for (int i = 0; i < room.Audio.Effects.Count; i++)
                if (room.Audio.Effects[i] != null && string.Equals(room.Audio.Effects[i].Id, id, StringComparison.Ordinal))
                    return i;
            return -1;
        }

        /// <summary>1 for ambient, 2 for an effect, 0 when the id is free.</summary>
        public static int Find(RoomDefinition room, string id)
        {
            if (FindAmbient(room, id) >= 0) return 1;
            if (FindEffect(room, id) >= 0) return 2;
            return 0;
        }

        private static ObjectDef FindObject(RoomDefinition room, string id)
        {
            if (room.Objects == null) return null;
            foreach (var obj in room.Objects)
                if (obj != null && string.Equals(obj.Id, id, StringComparison.Ordinal)) return obj;
            return null;
        }

        private static bool HasAffordance(ObjectDef obj, string verb)
        {
            if (obj.Affordances == null) return false;
            foreach (var affordance in obj.Affordances)
                if (affordance != null && string.Equals(affordance.Verb, verb, StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool Contains(IReadOnlyCollection<string> assets, string path)
        {
            foreach (var asset in assets)
                if (string.Equals(asset, path, StringComparison.Ordinal)) return true;
            return false;
        }
    }

    /// <summary>
    /// Adds an ambient track or an object effect. Undo removes the declaration; the imported file
    /// itself belongs to the project's assets and is not deleted (same rule as glTF import).
    /// </summary>
    public sealed class AddAudio : IEditCommand
    {
        private readonly AmbientAudioDef _ambient;
        private readonly EffectAudioDef _effect;
        private readonly IReadOnlyCollection<string> _assets;
        private bool _audioWasNull;
        private bool _listWasNull;
        private int _index;

        public AddAudio(AmbientAudioDef track, IReadOnlyCollection<string> availableAssets = null)
        {
            _ambient = track;
            _assets = availableAssets;
        }

        public AddAudio(EffectAudioDef effect, IReadOnlyCollection<string> availableAssets = null)
        {
            _effect = effect;
            _assets = availableAssets;
        }

        public string Name => _effect == null ? "Add ambient audio" : "Add audio effect";

        public void Apply(RoomDefinition room)
        {
            if (room == null) throw new ArgumentNullException(nameof(room));
            if (_ambient == null && _effect == null)
                throw new EditException("invalid_argument", "没有要添加的 audio");

            string id = _ambient != null ? _ambient.Id : _effect.Id;
            AudioEdit.EnsureUniqueId(room, id, null);
            AudioEdit.EnsureFile(_ambient != null ? _ambient.File : _effect.File, _assets);
            if (_ambient != null)
            {
                if (_ambient.Volume.HasValue && !IsUnit(_ambient.Volume.Value))
                    throw new EditException("invalid_argument", "audio volume 必须在 [0, 1]");
                if (_ambient.FadeMs.HasValue && (_ambient.FadeMs.Value < 0 || _ambient.FadeMs.Value > 10000))
                    throw new EditException("invalid_argument", "audio fade_ms 必须在 [0, 10000]");
            }
            else
            {
                if (_effect.Volume.HasValue && !IsUnit(_effect.Volume.Value))
                    throw new EditException("invalid_argument", "audio volume 必须在 [0, 1]");
                AudioEdit.EnsureEffect(room, _effect, null);
            }

            _audioWasNull = room.Audio == null;
            if (room.Audio == null) room.Audio = new AudioDef();

            if (_ambient != null)
            {
                _listWasNull = room.Audio.Ambient == null;
                if (_listWasNull) room.Audio.Ambient = new List<AmbientAudioDef>();
                _index = room.Audio.Ambient.Count;
                room.Audio.Ambient.Add(RoomCloner.AmbientAudio(_ambient));
            }
            else
            {
                _listWasNull = room.Audio.Effects == null;
                if (_listWasNull) room.Audio.Effects = new List<EffectAudioDef>();
                _index = room.Audio.Effects.Count;
                room.Audio.Effects.Add(RoomCloner.EffectAudio(_effect));
            }
        }

        public void Revert(RoomDefinition room)
        {
            if (room.Audio == null) return;
            if (_ambient != null)
            {
                room.Audio.Ambient.RemoveAt(_index);
                if (_listWasNull && room.Audio.Ambient.Count == 0) room.Audio.Ambient = null;
            }
            else
            {
                room.Audio.Effects.RemoveAt(_index);
                if (_listWasNull && room.Audio.Effects.Count == 0) room.Audio.Effects = null;
            }
            if (_audioWasNull && (room.Audio.Ambient == null || room.Audio.Ambient.Count == 0)
                && (room.Audio.Effects == null || room.Audio.Effects.Count == 0))
                room.Audio = null;
        }

        private static bool IsUnit(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0 && value <= 1;
        }
    }

    /// <summary>Replaces one audio declaration; undo restores the old one at the same position.</summary>
    public sealed class UpdateAudio : IEditCommand
    {
        private readonly string _id;
        private readonly AmbientAudioDef _ambient;
        private readonly EffectAudioDef _effect;
        private readonly IReadOnlyCollection<string> _assets;
        private AmbientAudioDef _previousAmbient;
        private EffectAudioDef _previousEffect;
        private int _index;

        public UpdateAudio(string id, AmbientAudioDef track, IReadOnlyCollection<string> availableAssets = null)
        {
            _id = id;
            _ambient = track;
            _assets = availableAssets;
        }

        public UpdateAudio(string id, EffectAudioDef effect, IReadOnlyCollection<string> availableAssets = null)
        {
            _id = id;
            _effect = effect;
            _assets = availableAssets;
        }

        public string Name => _effect == null ? "Update ambient audio" : "Update audio effect";

        public void Apply(RoomDefinition room)
        {
            if (room == null) throw new ArgumentNullException(nameof(room));
            if (string.IsNullOrWhiteSpace(_id))
                throw new EditException("invalid_argument", "audio id 不能为空");
            if (_ambient == null && _effect == null)
                throw new EditException("invalid_argument", "没有要更新的 audio");

            if (_ambient != null)
            {
                _index = AudioEdit.FindAmbient(room, _id);
                if (_index < 0) throw new EditException("unknown_target", "找不到 ambient audio: " + _id);
                if (!string.IsNullOrEmpty(_ambient.Id) && !string.Equals(_ambient.Id, _id, StringComparison.Ordinal))
                    throw new EditException("invalid_argument", "audio id 不能通过更新修改");

                AudioEdit.EnsureFile(_ambient.File, _assets);
                if (_ambient.Volume.HasValue && !IsUnit(_ambient.Volume.Value))
                    throw new EditException("invalid_argument", "audio volume 必须在 [0, 1]");
                if (_ambient.FadeMs.HasValue && (_ambient.FadeMs.Value < 0 || _ambient.FadeMs.Value > 10000))
                    throw new EditException("invalid_argument", "audio fade_ms 必须在 [0, 10000]");

                _previousAmbient = room.Audio.Ambient[_index];
                room.Audio.Ambient[_index] = RoomCloner.AmbientAudio(_ambient);
            }
            else
            {
                _index = AudioEdit.FindEffect(room, _id);
                if (_index < 0) throw new EditException("unknown_target", "找不到 audio effect: " + _id);
                if (!string.IsNullOrEmpty(_effect.Id) && !string.Equals(_effect.Id, _id, StringComparison.Ordinal))
                    throw new EditException("invalid_argument", "audio id 不能通过更新修改");

                AudioEdit.EnsureFile(_effect.File, _assets);
                if (_effect.Volume.HasValue && !IsUnit(_effect.Volume.Value))
                    throw new EditException("invalid_argument", "audio volume 必须在 [0, 1]");
                AudioEdit.EnsureEffect(room, _effect, _id);

                _previousEffect = room.Audio.Effects[_index];
                room.Audio.Effects[_index] = RoomCloner.EffectAudio(_effect);
            }
        }

        public void Revert(RoomDefinition room)
        {
            if (_ambient != null)
            {
                if (room.Audio == null || room.Audio.Ambient == null || _index >= room.Audio.Ambient.Count) return;
                room.Audio.Ambient[_index] = _previousAmbient;
            }
            else
            {
                if (room.Audio == null || room.Audio.Effects == null || _index >= room.Audio.Effects.Count) return;
                room.Audio.Effects[_index] = _previousEffect;
            }
        }

        private static bool IsUnit(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0 && value <= 1;
        }
    }

    /// <summary>Removes an ambient track or effect by id; undo restores it at its original position.</summary>
    public sealed class RemoveAudio : IEditCommand
    {
        private readonly string _id;
        private AmbientAudioDef _ambient;
        private EffectAudioDef _effect;
        private int _index;

        public RemoveAudio(string id) { _id = id; }

        public string Name => "Remove audio";

        public void Apply(RoomDefinition room)
        {
            if (room == null) throw new ArgumentNullException(nameof(room));
            _index = AudioEdit.FindAmbient(room, _id);
            if (_index >= 0)
            {
                _ambient = room.Audio.Ambient[_index];
                room.Audio.Ambient.RemoveAt(_index);
                return;
            }

            _index = AudioEdit.FindEffect(room, _id);
            if (_index >= 0)
            {
                _effect = room.Audio.Effects[_index];
                room.Audio.Effects.RemoveAt(_index);
                return;
            }

            throw new EditException("unknown_target", "找不到 audio: " + _id);
        }

        public void Revert(RoomDefinition room)
        {
            if (_ambient == null && _effect == null) return;
            if (room.Audio == null) room.Audio = new AudioDef();

            if (_ambient != null)
            {
                if (room.Audio.Ambient == null) room.Audio.Ambient = new List<AmbientAudioDef>();
                room.Audio.Ambient.Insert(_index, _ambient);
            }
            else
            {
                if (room.Audio.Effects == null) room.Audio.Effects = new List<EffectAudioDef>();
                room.Audio.Effects.Insert(_index, _effect);
            }
        }
    }
}
