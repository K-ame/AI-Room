using System;
using System.Collections.Generic;

namespace AIRoom.Core
{
    public sealed partial class World
    {
        // -----------------------------------------------------------------
        // Observe (spec section 9)
        // -----------------------------------------------------------------

        private ObserveResult BuildObserve(DateTime now)
        {
            var result = new ObserveResult
            {
                Time = new TimeInfo
                {
                    Local = FormatLocal(now),
                    Daypart = DaypartOf(now.Hour)
                },
                Self = BuildSelf(now),
                Zones = BuildZones(),
                Nearby = BuildNearby(),
                Recent = _log.Recent(_config.RecentLogCount, now),
                NextWakeHintMin = ComputeWakeHint(now),
                Revision = _revision
            };

            if (!_config.BystanderMode)
            {
                result.Observer = new ObserverInfo
                {
                    Present = _observerPresent,
                    SinceMin = _observerPresent
                        ? (int?)Math.Floor((now - _observerSince).TotalMinutes)
                        : null
                };
                var camera = _room.PrimaryCamera();
                if (camera != null)
                    result.Camera = new CameraInfo
                    {
                        Id = camera.Id,
                        Approachable = CanApproachNow(now)
                    };
            }

            return result;
        }

        private SelfInfo BuildSelf(DateTime now)
        {
            var self = new SelfInfo
            {
                At = AtOf(_self),
                Zone = _self.Zone,
                Posture = _self.Posture,
                LastEmotion = _self.LastEmotion,
                Queued = BuildQueued()
            };

            if (_current != null)
            {
                double remaining = (_current.End - now).TotalMinutes;
                if (remaining < 0) remaining = 0;
                self.Activity = new ActivityInfo
                {
                    Verb = ActivityVerb(_current.Segment),
                    Object = _current.Segment.ObjectId,
                    RemainingMin = Math.Round(remaining, 1),
                    Interruptible = _current.Segment.Interruptible
                };
            }

            self.BusyUntil = IsBusy() ? FormatLocal(EstimateBusyUntil(now)) : null;
            return self;
        }

        private List<string> BuildQueued()
        {
            var queued = new List<string>();
            foreach (var seg in _pending)
            {
                if (seg.Kind == SegKinds.Travel) continue;
                var entry = DescribeSegment(seg);
                if (!string.IsNullOrEmpty(entry)) queued.Add(entry);
                if (queued.Count >= 6) return queued;
            }

            foreach (var step in _queue)
            {
                var entry = DescribeStep(step);
                if (!string.IsNullOrEmpty(entry)) queued.Add(entry);
                if (queued.Count >= 6) return queued;
            }
            return queued;
        }

        private static string DescribeSegment(Segment seg)
        {
            var parts = new List<string>();
            parts.Add(seg.StepType ?? seg.Kind);
            if (!string.IsNullOrEmpty(seg.ObjectId)) parts.Add(seg.ObjectId);
            else if (!string.IsNullOrEmpty(seg.Label)) parts.Add(seg.Label);
            if (!string.IsNullOrEmpty(seg.Verb) && !string.Equals(seg.Verb, parts[0], StringComparison.Ordinal))
                parts.Add(seg.Verb);

            if (seg.Kind == SegKinds.Use || seg.Kind == SegKinds.Idle)
                parts.Add(Num(seg.StepMinutes) + "m");
            else if (seg.Kind == SegKinds.Look || seg.Kind == SegKinds.ApproachHold)
                parts.Add(Num(seg.Seconds) + "s");

            return string.Join(" ", parts.ToArray());
        }

        private static string DescribeStep(PlanStep step)
        {
            var type = NormalizeType(step.Type);
            if (type == null) return null;
            var parts = new List<string>();
            parts.Add(type);

            switch (type)
            {
                case StepTypes.GoTo:
                    if (!string.IsNullOrEmpty(step.Target)) parts.Add(step.Target);
                    break;
                case StepTypes.Use:
                    if (!string.IsNullOrEmpty(step.Object)) parts.Add(step.Object);
                    if (!string.IsNullOrEmpty(step.Verb)) parts.Add(step.Verb);
                    break;
                case StepTypes.Idle:
                    if (!string.IsNullOrEmpty(step.At)) parts.Add(step.At);
                    if (!string.IsNullOrEmpty(step.Posture)) parts.Add(step.Posture);
                    break;
                case StepTypes.Look:
                    if (!string.IsNullOrEmpty(step.Target)) parts.Add(step.Target);
                    break;
                case StepTypes.Emote:
                    if (!string.IsNullOrEmpty(step.Emotion)) parts.Add(step.Emotion);
                    break;
                case StepTypes.Say:
                    if (!string.IsNullOrEmpty(step.Text)) parts.Add(step.Text);
                    break;
            }

            if (step.DurationMin.HasValue) parts.Add(Num(step.DurationMin.Value) + "m");
            if (step.HoldS.HasValue) parts.Add(Num(step.HoldS.Value) + "s");
            return string.Join(" ", parts.ToArray());
        }

        private List<ZoneInfo> BuildZones()
        {
            var zones = new List<ZoneInfo>();
            foreach (var zone in _room.Zones ?? new List<ZoneDef>())
            {
                zones.Add(new ZoneInfo
                {
                    Id = zone.Id,
                    Label = zone.Label,
                    Purposes = zone.Purposes == null ? new List<string>() : new List<string>(zone.Purposes)
                });
            }
            return zones;
        }

        private List<NearbyObject> BuildNearby()
        {
            var ordered = new List<ObjectDef>();
            var rest = new List<ObjectDef>();
            foreach (var obj in _room.Objects ?? new List<ObjectDef>())
            {
                if (string.Equals(obj.Zone, _self.Zone, StringComparison.Ordinal)) ordered.Add(obj);
                else rest.Add(obj);
            }
            ordered.AddRange(rest);

            var nearby = new List<NearbyObject>();
            int limit = Math.Min(_config.MaxNearby, ordered.Count);
            for (int i = 0; i < limit; i++)
            {
                var obj = ordered[i];
                Dictionary<string, string> state = null;
                Dictionary<string, string> stored;
                if (_objectStates.TryGetValue(obj.Id, out stored) && stored.Count > 0)
                    state = new Dictionary<string, string>(stored, StringComparer.Ordinal);

                var can = new List<string>();
                foreach (var aff in obj.Affordances ?? new List<AffordanceDef>())
                {
                    if (string.IsNullOrWhiteSpace(aff.Verb)) continue;
                    if (!can.Contains(aff.Verb)) can.Add(aff.Verb);
                }

                nearby.Add(new NearbyObject
                {
                    Id = obj.Id,
                    Type = obj.Type,
                    Label = obj.Label,
                    Zone = obj.Zone,
                    State = state,
                    Can = can
                });
            }
            return nearby;
        }

        // -----------------------------------------------------------------
        // Estimates (spec sections 9.5 and 9.6)
        // -----------------------------------------------------------------

        private DateTime EstimateBusyUntil(DateTime now)
        {
            var end = now;
            var pose = PoseFromSelf();

            if (_current != null)
            {
                end = _current.End;
                if (_current.Segment.HasPose) ApplyPoseEffect(pose, _current.Segment);
            }

            foreach (var seg in _pending)
            {
                end = end.AddSeconds(seg.Seconds);
                if (seg.HasPose) ApplyPoseEffect(pose, seg);
            }

            foreach (var step in _queue)
            {
                var segments = BuildSegments(step, pose, end, false);
                foreach (var seg in segments)
                {
                    end = end.AddSeconds(seg.Seconds);
                    if (seg.HasPose) ApplyPoseEffect(pose, seg);
                }
            }

            return end;
        }
    }
}
