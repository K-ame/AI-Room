using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Editing
{
    /// <summary>Hand-written deep copy (the editing library has no serializer by design).</summary>
    internal static class RoomCloner
    {
        public static RoomDefinition Room(RoomDefinition room)
        {
            if (room == null) return null;
            return new RoomDefinition
            {
                Schema = room.Schema,
                Id = room.Id,
                Name = room.Name,
                Start = Start(room.Start),
                Zones = List(room.Zones, Zone),
                Objects = List(room.Objects, Object),
                Cameras = List(room.Cameras, Camera),
                Performances = List(room.Performances, Performance),
                Cues = List(room.Cues, Cue),
                Audio = Audio(room.Audio)
            };
        }

        internal static AudioDef Audio(AudioDef audio)
        {
            if (audio == null) return null;
            return new AudioDef
            {
                Ambient = List(audio.Ambient, AmbientAudio),
                Effects = List(audio.Effects, EffectAudio)
            };
        }

        internal static AmbientAudioDef AmbientAudio(AmbientAudioDef track)
        {
            if (track == null) return null;
            return new AmbientAudioDef
            {
                Id = track.Id,
                File = track.File,
                Volume = track.Volume,
                Loop = track.Loop,
                FadeMs = track.FadeMs
            };
        }

        internal static EffectAudioDef EffectAudio(EffectAudioDef effect)
        {
            if (effect == null) return null;
            return new EffectAudioDef
            {
                Id = effect.Id,
                File = effect.File,
                Volume = effect.Volume,
                On = AudioOn(effect.On),
                When = effect.When
            };
        }

        internal static AudioOnDef AudioOn(AudioOnDef on)
        {
            if (on == null) return null;
            return new AudioOnDef { Object = on.Object, Verb = on.Verb };
        }

        internal static StartDef Start(StartDef start)
        {
            if (start == null) return null;
            return new StartDef { Anchor = start.Anchor, Zone = start.Zone, Posture = start.Posture };
        }

        internal static ZoneDef Zone(ZoneDef zone)
        {
            if (zone == null) return null;
            return new ZoneDef
            {
                Id = zone.Id,
                Label = zone.Label,
                Purposes = Strings(zone.Purposes),
                Light = zone.Light
            };
        }

        internal static ObjectDef Object(ObjectDef obj)
        {
            if (obj == null) return null;
            return new ObjectDef
            {
                Id = obj.Id,
                Type = obj.Type,
                Label = obj.Label,
                Node = obj.Node,
                Zone = obj.Zone,
                Anchors = List(obj.Anchors, Anchor),
                Affordances = List(obj.Affordances, Affordance),
                States = States(obj.States),
                State = Map(obj.State),
                StateVisuals = Visuals(obj.StateVisuals),
                Inferred = obj.Inferred,
                Confirmed = obj.Confirmed
            };
        }

        internal static AnchorDef Anchor(AnchorDef anchor)
        {
            if (anchor == null) return null;
            return new AnchorDef
            {
                Id = anchor.Id,
                Pose = anchor.Pose,
                Pos = Floats(anchor.Pos),
                Facing = Facing(anchor.Facing)
            };
        }

        internal static AffordanceDef Affordance(AffordanceDef affordance)
        {
            if (affordance == null) return null;
            return new AffordanceDef
            {
                Verb = affordance.Verb,
                Anchor = affordance.Anchor,
                Sets = Map(affordance.Sets),
                DefaultDurationMin = affordance.DefaultDurationMin
            };
        }

        internal static CameraDef Camera(CameraDef camera)
        {
            if (camera == null) return null;
            return new CameraDef
            {
                Id = camera.Id,
                Label = camera.Label,
                Node = camera.Node,
                Pos = Floats(camera.Pos),
                LookAt = Floats(camera.LookAt),
                FovDeg = camera.FovDeg,
                Primary = camera.Primary,
                Role = camera.Role,
                ApproachAnchor = ApproachAnchor(camera.ApproachAnchor)
            };
        }

        internal static PerformanceDef Performance(PerformanceDef performance)
        {
            if (performance == null) return null;
            return new PerformanceDef
            {
                Id = performance.Id,
                Match = PerformanceMatch(performance.Match),
                Body = PerformanceBody(performance.Body),
                Expression = PerformanceExpression(performance.Expression),
                Props = List(performance.Props, PropClip),
                Micro = List(performance.Micro, MicroAction),
                Sounds = List(performance.Sounds, SoundCue)
            };
        }

        private static PerformanceMatchDef PerformanceMatch(PerformanceMatchDef match)
        {
            if (match == null) return null;
            return new PerformanceMatchDef { Verb = match.Verb, Object = match.Object, Anchor = match.Anchor };
        }

        private static PerformanceBodyDef PerformanceBody(PerformanceBodyDef body)
        {
            if (body == null) return null;
            return new PerformanceBodyDef { Clip = body.Clip, Loop = body.Loop };
        }

        private static PerformanceExpressionDef PerformanceExpression(PerformanceExpressionDef expression)
        {
            if (expression == null) return null;
            return new PerformanceExpressionDef { Name = expression.Name, Weight = expression.Weight };
        }

        private static PropClipDef PropClip(PropClipDef prop)
        {
            if (prop == null) return null;
            return new PropClipDef { Object = prop.Object, Clip = prop.Clip, Start = prop.Start, End = prop.End };
        }

        private static MicroActionDef MicroAction(MicroActionDef micro)
        {
            if (micro == null) return null;
            return new MicroActionDef { Clip = micro.Clip, At = micro.At };
        }

        private static SoundCueDef SoundCue(SoundCueDef sound)
        {
            if (sound == null) return null;
            return new SoundCueDef
            {
                On = sound.On,
                Clip = sound.Clip,
                Volume = sound.Volume,
                Loop = sound.Loop,
                Spatial = sound.Spatial
            };
        }

        internal static CueDef Cue(CueDef cue)
        {
            if (cue == null) return null;
            return new CueDef
            {
                Id = cue.Id,
                On = cue.On,
                Segment = cue.Segment,
                Gaze = cue.Gaze,
                State = cue.State,
                Camera = cue.Camera,
                Priority = cue.Priority,
                HoldS = cue.HoldS,
                MinDwellS = cue.MinDwellS
            };
        }

        internal static List<CameraDef> Cameras(List<CameraDef> cameras)
        {
            return List(cameras, Camera);
        }

        private static ApproachAnchorDef ApproachAnchor(ApproachAnchorDef anchor)
        {
            if (anchor == null) return null;
            return new ApproachAnchorDef { Pos = Floats(anchor.Pos), Facing = Facing(anchor.Facing) };
        }

        internal static FacingDef Facing(FacingDef facing)
        {
            if (facing == null) return null;
            return new FacingDef { Object = facing.Object, Yaw = facing.Yaw };
        }

        public static List<string> Strings(List<string> source)
        {
            return source == null ? null : new List<string>(source);
        }

        public static float[] Floats(float[] source)
        {
            return source == null ? null : (float[])source.Clone();
        }

        public static Dictionary<string, string> Map(Dictionary<string, string> source)
        {
            if (source == null) return null;
            var copy = new Dictionary<string, string>(source.Count);
            foreach (var pair in source) copy[pair.Key] = pair.Value;
            return copy;
        }

        public static Dictionary<string, List<string>> States(Dictionary<string, List<string>> source)
        {
            if (source == null) return null;
            var copy = new Dictionary<string, List<string>>(source.Count);
            foreach (var pair in source) copy[pair.Key] = Strings(pair.Value);
            return copy;
        }

        public static Dictionary<string, Dictionary<string, string>> Visuals(Dictionary<string, Dictionary<string, string>> source)
        {
            if (source == null) return null;
            var copy = new Dictionary<string, Dictionary<string, string>>(source.Count);
            foreach (var pair in source) copy[pair.Key] = Map(pair.Value);
            return copy;
        }

        private static List<T> List<T>(List<T> source, Func<T, T> clone) where T : class
        {
            if (source == null) return null;
            var copy = new List<T>(source.Count);
            foreach (var item in source) copy.Add(item == null ? null : clone(item));
            return copy;
        }
    }
}
