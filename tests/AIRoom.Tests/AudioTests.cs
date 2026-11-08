using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Editing.Commands;
using AIRoom.Host;
using AIRoom.Packaging;

namespace AIRoom.Tests
{
    /// <summary>Executable specification of docs/spec/audio.md (WP-13): declarations, editing, packaging.</summary>
    public sealed class AudioTests
    {
        private static readonly string[] Assets =
        {
            "assets/audio/rain.ogg",
            "assets/audio/typing.wav"
        };

        private static AudioDef Declaration()
        {
            return new AudioDef
            {
                Ambient = new List<AmbientAudioDef>
                {
                    new AmbientAudioDef
                    {
                        Id = "rain", File = "assets/audio/rain.ogg", Volume = 0.4, Loop = true, FadeMs = 800
                    }
                },
                Effects = new List<EffectAudioDef>
                {
                    new EffectAudioDef
                    {
                        Id = "typing", File = "assets/audio/typing.wav", Volume = 0.7,
                        On = new AudioOnDef { Object = "desk_pc", Verb = "use" }, When = AudioWhen.Start
                    }
                }
            };
        }

        private static RoomDefinition RoomWithAudio()
        {
            var room = Fx.Room();
            room.Audio = Declaration();
            return room;
        }

        private static void Rejected(RoomDocument doc, IEditCommand command, string reason)
        {
            var before = JsonSerializer.Serialize(doc.Room, AirJson.Indented);
            var error = Assert.Throws<EditException>(() => doc.Execute(command));
            if (reason != null) Assert.Equal(reason, error.Reason, command.Name + " reason");
            Assert.Equal(before, JsonSerializer.Serialize(doc.Room, AirJson.Indented),
                command.Name + " changed the room while failing");
        }

        [Spec("E-AUD-01", "ambient and effect audio are added through commands and undo/redo round-trips (audio 4)")]
        public void AddAudioRoundTrip()
        {
            var doc = new RoomDocument(Fx.Room());
            Assert.Null(doc.Room.Audio);

            doc.Execute(new AddAudio(Declaration().Ambient[0], Assets));
            doc.Execute(new AddAudio(Declaration().Effects[0], Assets));

            Assert.NotNull(doc.Room.Audio);
            Assert.Equal("rain", doc.Room.Audio.Ambient[0].Id);
            Assert.Equal("typing", doc.Room.Audio.Effects[0].Id);
            Assert.Equal(0, RoomValidator.Validate(doc.Room, Assets).Count,
                string.Join("; ", RoomValidator.Validate(doc.Room, Assets)));

            doc.Undo();
            Assert.Null(doc.Room.Audio.Effects);
            doc.Undo();
            Assert.Null(doc.Room.Audio);

            doc.Redo();
            Assert.Equal("rain", doc.Room.Audio.Ambient[0].Id);
            doc.Redo();
            Assert.Equal("typing", doc.Room.Audio.Effects[0].Id);

            // Duplicate ids are refused across ambient and effects; nothing changes.
            var duplicate = Declaration().Ambient[0];
            duplicate.File = "assets/audio/typing.wav";
            Rejected(doc, new AddAudio(duplicate, Assets), "duplicate_id");
        }

        [Spec("E-AUD-02", "update changes volume, loop, fade and binding, and undo restores the old entry (audio 4)")]
        public void UpdateAudioRoundTrip()
        {
            var doc = new RoomDocument(RoomWithAudio());

            var updated = Declaration().Ambient[0];
            updated.Volume = 0.9;
            updated.Loop = false;
            updated.FadeMs = 0;
            doc.Execute(new UpdateAudio("rain", updated, Assets));
            Assert.Near(0.9, doc.Room.Audio.Ambient[0].Volume.Value, 1e-9);
            Assert.Equal(false, doc.Room.Audio.Ambient[0].Loop.Value);
            Assert.Equal(0, doc.Room.Audio.Ambient[0].FadeMs.Value);

            doc.Undo();
            Assert.Near(0.4, doc.Room.Audio.Ambient[0].Volume.Value, 1e-9);
            Assert.Equal(true, doc.Room.Audio.Ambient[0].Loop.Value);
            Assert.Equal(800, doc.Room.Audio.Ambient[0].FadeMs.Value);

            // A second effect on the same object/verb/when is refused.
            var conflicting = Declaration().Effects[0];
            conflicting.Id = "typing_2";
            Rejected(doc, new AddAudio(conflicting, Assets), "duplicate_id");

            // Unknown object, unknown verb, bad when and an id change are all refused.
            var unknownObject = Declaration().Effects[0];
            unknownObject.Id = "typing_3";
            unknownObject.On = new AudioOnDef { Object = "nope", Verb = "use" };
            Rejected(doc, new AddAudio(unknownObject, Assets), "unknown_target");

            var unknownVerb = Declaration().Effects[0];
            unknownVerb.Id = "typing_4";
            unknownVerb.On = new AudioOnDef { Object = "desk_pc", Verb = "dance" };
            Rejected(doc, new AddAudio(unknownVerb, Assets), "unknown_target");

            var badWhen = Declaration().Effects[0];
            badWhen.Id = "typing_5";
            badWhen.When = "middle";
            Rejected(doc, new AddAudio(badWhen, Assets), "invalid_argument");

            var renamed = Declaration().Ambient[0];
            renamed.Id = "rain_2";
            Rejected(doc, new UpdateAudio("rain", renamed, Assets), "invalid_argument");
        }

        [Spec("E-AUD-03", "remove restores at the original position and add undo removes the whole audio node (audio 4)")]
        public void RemoveAudioUndo()
        {
            var room = RoomWithAudio();
            room.Audio.Ambient.Add(new AmbientAudioDef { Id = "birds", File = "assets/audio/birds.ogg" });
            var doc = new RoomDocument(room);
            var assets = Assets.Concat(new[] { "assets/audio/birds.ogg" }).ToArray();

            doc.Execute(new RemoveAudio("birds"));
            Assert.Equal(1, doc.Room.Audio.Ambient.Count);
            doc.Undo();
            Assert.Equal(2, doc.Room.Audio.Ambient.Count);
            Assert.Equal("birds", doc.Room.Audio.Ambient[1].Id);

            doc.Execute(new RemoveAudio("birds"));
            doc.Execute(new RemoveAudio("rain"));
            doc.Execute(new RemoveAudio("typing"));
            Assert.True(doc.Room.Audio.Ambient == null || doc.Room.Audio.Ambient.Count == 0);
            Assert.True(doc.Room.Audio.Effects == null || doc.Room.Audio.Effects.Count == 0);
            doc.Undo();
            doc.Undo();
            doc.Undo();
            Assert.Equal("rain", doc.Room.Audio.Ambient[0].Id);
            Assert.Equal("birds", doc.Room.Audio.Ambient[1].Id);
            Assert.Equal("typing", doc.Room.Audio.Effects[0].Id);
            Assert.Equal(0, RoomValidator.Validate(doc.Room, assets).Count,
                string.Join("; ", RoomValidator.Validate(doc.Room, assets)));

            Rejected(doc, new RemoveAudio("missing"), "unknown_target");

            // Undoing the first add returns the whole node to null.
            var fresh = new RoomDocument(Fx.Room());
            fresh.Execute(new AddAudio(Declaration().Ambient[0], Assets));
            fresh.Undo();
            Assert.Null(fresh.Room.Audio);
        }

        [Spec("E-AUD-04", "dangling files are refused by the commands and reported by the validator (audio 4, R-AUD-2)")]
        public void DanglingReferences()
        {
            var doc = new RoomDocument(Fx.Room());
            var missing = new AmbientAudioDef { Id = "rain", File = "assets/audio/missing.ogg" };
            Rejected(doc, new AddAudio(missing, Assets), "invalid_argument");

            // Without an asset list the command only checks shape; the validator reports the gap.
            doc.Execute(new AddAudio(missing));
            var problems = RoomValidator.Validate(doc.Room, Assets);
            Assert.Contains(string.Join("\n", problems), "不在包内");
            Assert.Contains(string.Join("\n", problems), "assets/audio/missing.ogg");

            // Wrong folder and wrong extension are structural errors.
            var wrongFolder = new AmbientAudioDef { Id = "rain", File = "assets/rain.ogg" };
            Assert.Contains(string.Join("\n", RoomValidator.Validate(new RoomDefinition
            {
                Schema = "airoom.room/0.2", Id = "x",
                Audio = new AudioDef { Ambient = new List<AmbientAudioDef> { wrongFolder } }
            })), "assets/audio/");

            var wrongType = new AmbientAudioDef { Id = "rain", File = "assets/audio/rain.mp3" };
            Assert.Contains(string.Join("\n", RoomValidator.Validate(new RoomDefinition
            {
                Schema = "airoom.room/0.2", Id = "x",
                Audio = new AudioDef { Ambient = new List<AmbientAudioDef> { wrongType } }
            })), ".ogg");
        }
    }

    public sealed class AudioPackageTests
    {
        private static AudioDef Declaration()
        {
            return new AudioDef
            {
                Ambient = new List<AmbientAudioDef>
                {
                    new AmbientAudioDef { Id = "rain", File = "assets/audio/rain.ogg" }
                },
                Effects = new List<EffectAudioDef>
                {
                    new EffectAudioDef
                    {
                        Id = "typing", File = "assets/audio/typing.wav",
                        On = new AudioOnDef { Object = "desk_pc", Verb = "use" }
                    }
                }
            };
        }

        private static void SetRoom(Pkg pkg, AudioDef audio)
        {
            var room = Fx.Room();
            room.Audio = audio;
            pkg.Source.SetContent("room.airoom.json",
                Encoding.UTF8.GetBytes(JsonSerializer.Serialize(room, AirJson.Indented)));
            pkg.Sync();
        }

        private static byte[] Sound(int bytes)
        {
            var data = new byte[bytes];
            data[0] = 0x4F; // a non-empty payload is enough for the size rules
            return data;
        }

        [Spec("P-15", "audio declarations need a listed .ogg/.wav and stay within size budgets; empty audio is valid (R-AUD-1..3)")]
        public void AudioPackageRules()
        {
            // No audio field and an empty audio object are both valid.
            var plain = Pkg.Valid();
            Assert.Equal(0, Issues.Validate(plain.Source).Count, Issues.Describe(Issues.Validate(plain.Source)));

            var empty = Pkg.Valid();
            SetRoom(empty, new AudioDef());
            Assert.Equal(0, Issues.Validate(empty.Source).Count, Issues.Describe(Issues.Validate(empty.Source)));

            // A reference without a file in the package is asset_missing.
            var missing = Pkg.Valid();
            SetRoom(missing, Declaration());
            Issues.Has(Issues.Validate(missing.Source), PackageIssueCodes.AssetMissing, "assets/audio/rain.ogg");

            // Listing both files makes the package pass.
            var present = Pkg.Valid();
            present.Source.Add("assets/audio/rain.ogg", Sound(16));
            present.Source.Add("assets/audio/typing.wav", Sound(16));
            SetRoom(present, Declaration());
            Assert.Equal(0, Issues.Validate(present.Source).Count, Issues.Describe(Issues.Validate(present.Source)));

            // A wrong extension and a wrong folder are room_invalid.
            var wrongType = Pkg.Valid();
            wrongType.Source.Add("assets/audio/rain.mp3", Sound(16));
            var bad = Declaration();
            bad.Ambient[0].File = "assets/audio/rain.mp3";
            SetRoom(wrongType, bad);
            Issues.Has(Issues.Validate(wrongType.Source), PackageIssueCodes.RoomInvalid);

            var wrongFolder = Pkg.Valid();
            wrongFolder.Source.Add("assets/rain.ogg", Sound(16));
            var badFolder = Declaration();
            badFolder.Ambient[0].File = "assets/rain.ogg";
            SetRoom(wrongFolder, badFolder);
            Issues.Has(Issues.Validate(wrongFolder.Source), PackageIssueCodes.RoomInvalid);

            // Per-file and total budgets are enforced (limits are configurable for the test).
            var small = new PackageLimits { MaxAudioFileBytes = 16, MaxAudioTotalBytes = 24 };
            var large = Pkg.Valid();
            large.Source.Add("assets/audio/rain.ogg", Sound(17));
            large.Source.Add("assets/audio/typing.wav", Sound(16));
            SetRoom(large, Declaration());
            var tooLarge = Issues.Validate(large.Source, false, small);
            Issues.Has(tooLarge, PackageIssueCodes.TooLarge, "assets/audio/rain.ogg");

            var total = Pkg.Valid();
            total.Source.Add("assets/audio/rain.ogg", Sound(16));
            total.Source.Add("assets/audio/typing.wav", Sound(16));
            SetRoom(total, Declaration());
            Issues.Has(Issues.Validate(total.Source, false, small), PackageIssueCodes.TooLarge);
        }
    }
}
