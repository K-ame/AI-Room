using System;
using System.Collections.Generic;
using System.Text;
using AIRoom.Core;
using AIRoom.Presentation;

namespace AIRoom.Tests
{
    /// <summary>
    /// Playback-side audio: room effects and performance sounds are decided by a pure director fed by
    /// the same snapshot diff the camera uses (audio.md sections 2 and 5, performance-layer.md section 6).
    /// Decoding and mixing are Unity's job; the header probe keeps the format rules testable here.
    /// </summary>
    public sealed class RuntimeAudioTests
    {
        private static readonly DateTime T0 = Fx.T0;

        private static RoomDefinition Room()
        {
            var room = Fx.Room();
            room.Audio = new AudioDef
            {
                Ambient = new List<AmbientAudioDef>
                {
                    new AmbientAudioDef { Id = "rain", File = "assets/audio/rain.ogg", Volume = 0.4, FadeMs = 800 }
                },
                Effects = new List<EffectAudioDef>
                {
                    new EffectAudioDef
                    {
                        Id = "typing",
                        File = "assets/audio/typing.wav",
                        On = new AudioOnDef { Object = "desk_pc", Verb = "use" },
                        When = "start"
                    },
                    new EffectAudioDef
                    {
                        Id = "typing_end",
                        File = "assets/audio/typing_end.wav",
                        On = new AudioOnDef { Object = "desk_pc", Verb = "use" },
                        When = "finish"
                    }
                }
            };
            room.Performances = new List<PerformanceDef>
            {
                new PerformanceDef
                {
                    Id = "draw",
                    Match = new PerformanceMatchDef { Verb = "use" },
                    Micro = new List<MicroActionDef>
                    {
                        new MicroActionDef { Clip = "early_glance", At = MicroActionPhases.Early },
                        new MicroActionDef { Clip = "mid_sip", At = MicroActionPhases.Mid },
                        new MicroActionDef { Clip = "late_stretch", At = MicroActionPhases.Late }
                    },
                    Sounds = new List<SoundCueDef>
                    {
                        new SoundCueDef { On = "start", Clip = "assets/audio/start.ogg" },
                        new SoundCueDef { On = "end", Clip = "assets/audio/end.ogg" },
                        new SoundCueDef { On = "gaze", Clip = "assets/audio/gaze.ogg", Volume = 0.4 },
                        new SoundCueDef { On = "state:cup_01", Clip = "assets/audio/state.ogg", Loop = true },
                        new SoundCueDef { On = "micro:early_glance", Clip = "assets/audio/micro_early.ogg" },
                        new SoundCueDef { On = "micro:mid_sip", Clip = "assets/audio/micro_mid.ogg" },
                        new SoundCueDef { On = "micro:late_stretch", Clip = "assets/audio/micro_late.ogg" }
                    }
                }
            };
            return room;
        }

        private static Segment UseSegment(string verb = "use")
        {
            return new Segment
            {
                Kind = SegKinds.Use,
                StepType = StepTypes.Use,
                Verb = verb,
                ObjectId = "desk_pc",
                Label = "desk_pc",
                Seconds = 60,
                Interruptible = true
            };
        }

        private static WorldSnapshot Snapshot(DateTime cursor, DateTime segmentStart, Segment segment,
            string gaze, params string[] statePairs)
        {
            var states = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            for (int i = 0; i + 2 < statePairs.Length; i += 3)
            {
                Dictionary<string, string> values;
                if (!states.TryGetValue(statePairs[i], out values))
                {
                    values = new Dictionary<string, string>(StringComparer.Ordinal);
                    states[statePairs[i]] = values;
                }
                values[statePairs[i + 1]] = statePairs[i + 2];
            }

            return new WorldSnapshot
            {
                Schema = SnapshotSchemas.Current,
                Cursor = cursor,
                Self = new SelfState { Gaze = gaze, AnchorKey = "desk_chair/seat" },
                ObjectStates = states,
                Current = segment == null
                    ? null
                    : new ActiveSegment
                    {
                        Segment = segment,
                        Start = segmentStart,
                        End = segmentStart.AddSeconds(60)
                    }
            };
        }

        private static AudioCue Find(List<AudioCue> cues, string clip)
        {
            foreach (AudioCue cue in cues)
                if (string.Equals(cue.Clip, clip, StringComparison.Ordinal)) return cue;
            return null;
        }

        // ---------------------------------------------------------------- E-AUD-05

        [Spec("E-AUD-05", "room ambient and effects follow observed segments; interrupted ones stay silent")]
        public void RoomAudioTriggers()
        {
            var director = new RuntimeAudioDirector(Room());
            Assert.Equal(1, director.Ambient.Count, "ambient declarations are exposed to the player");
            Assert.Equal("rain", director.Ambient[0].Id);

            var cues = new List<AudioCue>();
            director.Observe(Snapshot(T0, T0, null, null), T0, cues);
            Assert.Equal(0, cues.Count, "the first snapshot only primes");
            Assert.False(director.SegmentChanged, "the baseline is not a segment boundary");

            // A draw segment starts: the room's start effect, the performance start sound and the
            // deterministic early micro sound all fire from the same event.
            director.Observe(Snapshot(T0.AddSeconds(1), T0.AddSeconds(1), UseSegment(), null), T0.AddSeconds(1), cues);
            Assert.True(director.SegmentChanged, "a new segment is a boundary");
            AudioCue typing = Find(cues, "assets/audio/typing.wav");
            Assert.True(typing != null, "the room effect fires on segment start");
            Assert.Equal(0.7, typing.Volume, "room effects default to volume 0.7");
            Assert.False(typing.Loop, "room effects are one-shots");
            Assert.False(typing.Spatial, "room effects are 2D");
            Assert.True(Find(cues, "assets/audio/start.ogg") != null, "the performance start sound fires");
            Assert.True(Find(cues, "assets/audio/micro_early.ogg") != null,
                "the early micro sound fires when its phase begins; cues=" +
                string.Join(",", cues.ConvertAll(c => c.Clip)));
            Assert.Null(Find(cues, "assets/audio/end.ogg"), "the end sound waits for the boundary");

            // Gaze and state sounds come from the same performance while it is active.
            cues.Clear();
            director.Observe(Snapshot(T0.AddSeconds(2), T0.AddSeconds(1), UseSegment(), "desk_pc",
                "cup_01", "fill", "half"), T0.AddSeconds(2), cues);
            AudioCue gaze = Find(cues, "assets/audio/gaze.ogg");
            Assert.True(gaze != null, "a gaze change fires the gaze sound");
            Assert.Equal(0.4, gaze.Volume, "the declared volume is kept");
            AudioCue state = Find(cues, "assets/audio/state.ogg");
            Assert.True(state != null, "an object state change fires its sound");
            Assert.True(state.Loop, "loop is carried through");

            // A segment replaced before its End is interrupted: no finish effect and no end sound.
            cues.Clear();
            director.Observe(Snapshot(T0.AddSeconds(10), T0.AddSeconds(10), UseSegment("read"), "desk_pc",
                "cup_01", "fill", "half"), T0.AddSeconds(10), cues);
            Assert.Null(Find(cues, "assets/audio/typing_end.wav"), "interrupted segments do not finish");
            Assert.Null(Find(cues, "assets/audio/end.ogg"), "interrupted performances have no end sound");

            // Restart a performed segment, then let it reach its End.
            director.Observe(Snapshot(T0.AddSeconds(11), T0.AddSeconds(11), UseSegment(), "desk_pc",
                "cup_01", "fill", "half"), T0.AddSeconds(11), cues);
            cues.Clear();
            director.Observe(Snapshot(T0.AddSeconds(72), T0.AddSeconds(11), null, "desk_pc",
                "cup_01", "fill", "half"), T0.AddSeconds(72), cues);
            Assert.True(Find(cues, "assets/audio/typing_end.wav") != null, "a completed segment fires the finish effect");
            Assert.True(Find(cues, "assets/audio/end.ogg") != null, "a completed performance fires the end sound");
        }

        [Spec("E-AUD-05", "room ambient and effects follow observed segments; interrupted ones stay silent")]
        public void PerformanceSpecificity()
        {
            var room = Room();
            room.Performances.Add(new PerformanceDef
            {
                Id = "draw_desk",
                Match = new PerformanceMatchDef { Verb = "use", Object = "desk_pc" },
                Sounds = new List<SoundCueDef>
                {
                    new SoundCueDef { On = "start", Clip = "assets/audio/specific.ogg" }
                }
            });

            var director = new RuntimeAudioDirector(room);
            var cues = new List<AudioCue>();
            director.Observe(Snapshot(T0, T0, null, null), T0, cues);
            director.Observe(Snapshot(T0.AddSeconds(1), T0.AddSeconds(1), UseSegment(), null), T0.AddSeconds(1), cues);

            Assert.True(Find(cues, "assets/audio/specific.ogg") != null,
                "the verb+object performance wins over the verb-only one");
            Assert.Null(Find(cues, "assets/audio/start.ogg"),
                "the generic performance's sounds do not fire alongside the specific one");
        }

        // ---------------------------------------------------------------- E-PF-10

        [Spec("E-PF-10", "performance sounds follow the selected micro phase once per segment")]
        public void MicroPhaseSounds()
        {
            var director = new RuntimeAudioDirector(Room());
            var cues = new List<AudioCue>();
            director.Observe(Snapshot(T0, T0, null, null), T0, cues);
            director.Observe(Snapshot(T0.AddSeconds(1), T0.AddSeconds(1), UseSegment(), null), T0.AddSeconds(1), cues);
            Assert.True(Find(cues, "assets/audio/micro_early.ogg") != null, "progress 0 enters early");

            // 20 s of 60 s is still early; 21 s crosses the 0.34 boundary.
            cues.Clear();
            director.Tick(T0.AddSeconds(21), cues);
            Assert.Null(Find(cues, "assets/audio/micro_mid.ogg"), "0.333 is still the early phase");

            cues.Clear();
            director.Tick(T0.AddSeconds(22), cues);
            Assert.True(Find(cues, "assets/audio/micro_mid.ogg") != null, "0.35 enters mid");

            cues.Clear();
            director.Tick(T0.AddSeconds(23), cues);
            Assert.Equal(0, cues.Count, "a phase fires once, not every frame");

            cues.Clear();
            director.Tick(T0.AddSeconds(42), cues);
            Assert.True(Find(cues, "assets/audio/micro_late.ogg") != null, "0.683 enters late");
        }

        // ---------------------------------------------------------------- E-AUD-06

        [Spec("E-AUD-06", "the playback probe accepts only Vorbis/PCM at 44.1 or 48 kHz")]
        public void AudioFileFormats()
        {
            int rate;
            string error;

            Assert.True(AudioFileProbe.TryRead(Wav(1, 48000), out rate, out error), "PCM 48 kHz is valid");
            Assert.Equal(48000, rate);
            Assert.True(AudioFileProbe.TryRead(Wav(1, 44100), out rate, out error), "PCM 44.1 kHz is valid");
            Assert.Equal(44100, rate);

            Assert.False(AudioFileProbe.TryRead(Wav(3, 48000), out rate, out error), "float WAV is not PCM");
            Assert.False(AudioFileProbe.TryRead(Wav(1, 22050), out rate, out error), "22.05 kHz is outside the spec");

            Assert.True(AudioFileProbe.TryRead(Ogg(44100), out rate, out error), "Vorbis 44.1 kHz is valid");
            Assert.Equal(44100, rate);
            Assert.True(AudioFileProbe.TryRead(Ogg(48000), out rate, out error), "Vorbis 48 kHz is valid");

            Assert.False(AudioFileProbe.TryRead(Ogg(96000), out rate, out error), "96 kHz is outside the spec");
            Assert.False(AudioFileProbe.TryRead(Opus(), out rate, out error), "Ogg Opus is not Vorbis");
            Assert.False(AudioFileProbe.TryRead(new byte[4], out rate, out error), "a stub is not audio");
            Assert.False(AudioFileProbe.TryRead(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 },
                out rate, out error), "unknown containers are rejected");
        }

        private static byte[] Wav(int format, int sampleRate)
        {
            var data = new byte[44];
            Ascii(data, 0, "RIFF");
            Int32(data, 4, data.Length - 8);
            Ascii(data, 8, "WAVE");
            Ascii(data, 12, "fmt ");
            Int32(data, 16, 16);
            UInt16(data, 20, format);
            UInt16(data, 22, 1);
            Int32(data, 24, sampleRate);
            Int32(data, 28, sampleRate * 2);
            UInt16(data, 32, 2);
            UInt16(data, 34, 16);
            Ascii(data, 36, "data");
            Int32(data, 40, 0);
            return data;
        }

        private static byte[] Ogg(int sampleRate)
        {
            var packet = new byte[16];
            packet[0] = 1;
            Ascii(packet, 1, "vorbis");
            Int32(packet, 7, 0);
            packet[11] = 2;
            Int32(packet, 12, sampleRate);

            var data = new byte[28 + packet.Length];
            Ascii(data, 0, "OggS");
            data[26] = 1;
            data[27] = (byte)packet.Length;
            Array.Copy(packet, 0, data, 28, packet.Length);
            return data;
        }

        private static byte[] Opus()
        {
            var packet = new byte[19];
            Ascii(packet, 0, "OpusHead");
            packet[8] = 1;

            var data = new byte[28 + packet.Length];
            Ascii(data, 0, "OggS");
            data[26] = 1;
            data[27] = (byte)packet.Length;
            Array.Copy(packet, 0, data, 28, packet.Length);
            return data;
        }

        private static void Ascii(byte[] data, int offset, string text)
        {
            Encoding.ASCII.GetBytes(text, 0, text.Length, data, offset);
        }

        private static void Int32(byte[] data, int offset, int value)
        {
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
            data[offset + 2] = (byte)(value >> 16);
            data[offset + 3] = (byte)(value >> 24);
        }

        private static void UInt16(byte[] data, int offset, int value)
        {
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
        }
    }
}
