using System;
using System.Collections.Generic;

namespace AIRoom.Core
{
    public sealed partial class World
    {
        // -----------------------------------------------------------------
        // Plan (spec section 5)
        // -----------------------------------------------------------------

        private PlanResult PlanCore(PlanRequest request, DateTime now, List<Action> notes)
        {
            var result = new PlanResult();

            string planId = request == null ? null : Trim(request.PlanId);
            if (!string.IsNullOrEmpty(planId))
            {
                if (!IsValidPlanId(planId))
                {
                    result.Rejected.Add(Reject(-1, Reasons.InvalidParam, _text.PlanIdInvalid));
                    result.NextWakeHintMin = ComputeWakeHint(now);
                    return CompletePlan(request, result);
                }

                PlanResult cached;
                if (_planResults.TryGetValue(planId, out cached)) return ClonePlanResult(cached);
            }

            if (request != null && request.IfRevision.HasValue && request.IfRevision.Value != _revision)
            {
                result.Rejected.Add(Reject(-1, Reasons.StaleObserve, _text.StaleRevision(_revision)));
                result.NextWakeHintMin = ComputeWakeHint(now);
                return CompletePlan(request, result);
            }

            if (request == null || request.Steps == null || request.Steps.Count == 0)
            {
                result.Rejected.Add(Reject(-1, Reasons.InvalidParam, _text.StepsEmpty));
                result.NextWakeHintMin = ComputeWakeHint(now);
                return CompletePlan(request, result);
            }

            if (request.Steps.Count > _config.MaxStepsPerPlan)
            {
                result.Rejected.Add(Reject(-1, Reasons.TooManySteps,
                    _text.TooManySteps(_config.MaxStepsPerPlan)));
                result.NextWakeHintMin = ComputeWakeHint(now);
                return CompletePlan(request, result);
            }

            if (!request.Replace && _queue.Count + request.Steps.Count > _config.MaxQueue)
            {
                result.Rejected.Add(Reject(-1, Reasons.TooManySteps,
                    _text.QueueFull(_config.MaxQueue, _queue.Count)));
                result.NextWakeHintMin = ComputeWakeHint(now);
                return CompletePlan(request, result);
            }

            var normalized = new List<PlanStep>();
            bool approachSeen = false;
            for (int i = 0; i < request.Steps.Count; i++)
            {
                var step = request.Steps[i];
                bool isApproach = step != null && NormalizeType(step.Type) == StepTypes.ApproachCamera;
                PlanStep clean;
                var rejected = ValidateStep(step, i, request.Replace, approachSeen, now, out clean);
                if (rejected != null) result.Rejected.Add(rejected);
                else normalized.Add(clean);
                if (isApproach) approachSeen = true;
            }

            if (result.Rejected.Count > 0)
            {
                result.NextWakeHintMin = ComputeWakeHint(now);
                return CompletePlan(request, result);
            }

            if (request.Replace)
            {
                _queue.Clear();
                _pending.Clear();
                if (_current != null && _current.Segment.Interruptible)
                    InterruptCurrent(now, notes);
            }

            _queue.AddRange(normalized);
            AdvanceTo(now, notes);
            BumpRevision();

            result.Accepted = true;
            result.ExpectedEnd = FormatEnd(EstimateBusyUntil(now), now);
            result.NextWakeHintMin = ComputeWakeHint(now);
            return CompletePlan(request, result);
        }

        private PlanResult CompletePlan(PlanRequest request, PlanResult result)
        {
            result.PlanId = request == null ? null : Trim(request.PlanId);
            result.Revision = _revision;
            // Only accepted plans are cached: they are the ones with a side effect (enqueued
            // steps). A rejected id must stay retryable, or a stale_observe rejection would
            // keep replaying forever after the Agent observes again and fixes the plan.
            if (result.Accepted && !string.IsNullOrEmpty(result.PlanId) && IsValidPlanId(result.PlanId)
                && !_planResults.ContainsKey(result.PlanId))
            {
                _planResults[result.PlanId] = ClonePlanResult(result);
                _planResultOrder.Enqueue(result.PlanId);
                while (_planResultOrder.Count > MaxCachedPlanResults)
                {
                    string oldest = _planResultOrder.Dequeue();
                    _planResults.Remove(oldest);
                }
            }
            return result;
        }

        private static bool IsValidPlanId(string planId)
        {
            if (planId.Length == 0 || planId.Length > 64) return false;
            foreach (char c in planId)
            {
                if (c < 0x20 || c == 0x7F) return false;
            }
            return true;
        }

        private static PlanResult ClonePlanResult(PlanResult source)
        {
            var copy = new PlanResult
            {
                Accepted = source.Accepted,
                ExpectedEnd = source.ExpectedEnd,
                NextWakeHintMin = source.NextWakeHintMin,
                PlanId = source.PlanId,
                Revision = source.Revision
            };
            if (source.Rejected != null)
            {
                foreach (var rejected in source.Rejected)
                {
                    copy.Rejected.Add(new RejectedStep
                    {
                        Index = rejected.Index,
                        Reason = rejected.Reason,
                        Detail = rejected.Detail
                    });
                }
            }
            return copy;
        }

        private static RejectedStep Reject(int index, string reason, string detail)
        {
            return new RejectedStep { Index = index, Reason = reason, Detail = detail };
        }

        private RejectedStep ValidateStep(PlanStep step, int index, bool replace, bool approachSeen,
            DateTime now, out PlanStep normalized)
        {
            normalized = null;
            if (step == null) return Reject(index, Reasons.InvalidParam, _text.StepNull);

            var type = NormalizeType(step.Type);
            if (type == null) return Reject(index, Reasons.InvalidParam, _text.TypeRequired);

            switch (type)
            {
                case StepTypes.GoTo: return ValidateGoTo(step, index, out normalized);
                case StepTypes.Use: return ValidateUse(step, index, out normalized);
                case StepTypes.Idle: return ValidateIdle(step, index, out normalized);
                case StepTypes.Look: return ValidateLook(step, index, out normalized);
                case StepTypes.Emote: return ValidateEmote(step, index, out normalized);
                case StepTypes.Say: return ValidateSay(step, index, out normalized);
                case StepTypes.ApproachCamera:
                    return ValidateApproach(step, index, replace, approachSeen, now, out normalized);
                default:
                    return Reject(index, Reasons.InvalidParam, _text.UnknownType(step.Type));
            }
        }

        private RejectedStep ValidateGoTo(PlanStep step, int index, out PlanStep normalized)
        {
            normalized = null;
            var target = Trim(step.Target);
            if (string.IsNullOrEmpty(target))
                return Reject(index, Reasons.InvalidParam, _text.GoToTarget);

            var camera = _room.PrimaryCamera();
            if (camera != null && string.Equals(target, camera.Id, StringComparison.Ordinal))
            {
                if (!HasApproachPoint(camera))
                    return Reject(index, Reasons.NoCamera, _text.NoApproachPoint);
                normalized = Clean(step, StepTypes.GoTo, target: target);
                return null;
            }

            if (string.Equals(target, "camera", StringComparison.Ordinal))
            {
                if (camera == null)
                    return Reject(index, Reasons.NoCamera, _text.NoCamera);
                if (!HasApproachPoint(camera))
                    return Reject(index, Reasons.NoCamera, _text.NoApproachPoint);
                normalized = Clean(step, StepTypes.GoTo, target: target);
                return null;
            }

            if (FindZone(target) != null || FindObject(target) != null)
            {
                normalized = Clean(step, StepTypes.GoTo, target: target);
                return null;
            }

            return Reject(index, Reasons.UnknownTarget, _text.TargetNotFound(target));
        }

        private RejectedStep ValidateUse(PlanStep step, int index, out PlanStep normalized)
        {
            normalized = null;
            var objectId = Trim(step.Object);
            var verb = Trim(step.Verb);
            if (string.IsNullOrEmpty(objectId)) return Reject(index, Reasons.InvalidParam, _text.UseObject);
            if (string.IsNullOrEmpty(verb)) return Reject(index, Reasons.InvalidParam, _text.UseVerb);

            var obj = FindObject(objectId);
            if (obj == null) return Reject(index, Reasons.UnknownTarget, _text.ObjectNotFound(objectId));
            if (FindAffordance(obj, verb) == null)
                return Reject(index, Reasons.VerbNotSupported, _text.VerbNotSupported(objectId, verb));

            if (!DurationInRange(step.DurationMin))
                return Reject(index, Reasons.InvalidParam,
                    _text.DurationRange(Num(_config.MinDurationMin), Num(_config.MaxDurationMin)));

            normalized = Clean(step, StepTypes.Use, objectId: objectId, verb: verb);
            return null;
        }

        private RejectedStep ValidateIdle(PlanStep step, int index, out PlanStep normalized)
        {
            normalized = null;
            var posture = NormalizePosture(step.Posture);
            if (posture == null)
                return Reject(index, Reasons.InvalidParam, _text.PostureInvalid);

            var at = Trim(step.At);
            if (posture == "stand")
            {
                if (!string.IsNullOrEmpty(at) && FindObject(at) == null && FindZone(at) == null)
                    return Reject(index, Reasons.UnknownTarget, _text.TargetNotFound(at));
            }
            else
            {
                if (string.IsNullOrEmpty(at))
                    return Reject(index, Reasons.InvalidParam, _text.AtRequired(posture));
                var obj = FindObject(at);
                if (obj == null) return Reject(index, Reasons.UnknownTarget, _text.ObjectNotFound(at));
                if (FindAffordance(obj, posture) == null)
                    return Reject(index, Reasons.VerbNotSupported, _text.VerbNotSupported(at, posture));
            }

            if (!DurationInRange(step.DurationMin))
                return Reject(index, Reasons.InvalidParam,
                    _text.DurationRange(Num(_config.MinDurationMin), Num(_config.MaxDurationMin)));

            normalized = Clean(step, StepTypes.Idle, at: string.IsNullOrEmpty(at) ? null : at, posture: posture);
            return null;
        }

        private RejectedStep ValidateLook(PlanStep step, int index, out PlanStep normalized)
        {
            normalized = null;
            var target = Trim(step.Target);
            if (string.IsNullOrEmpty(target))
                return Reject(index, Reasons.InvalidParam, _text.LookTarget);

            if (string.Equals(target, "observer", StringComparison.Ordinal))
            {
                if (_config.BystanderMode)
                    return Reject(index, Reasons.ObserverHidden, _text.ObserverHidden);
            }
            else if (string.Equals(target, "camera", StringComparison.Ordinal))
            {
                if (_config.BystanderMode)
                    return Reject(index, Reasons.ObserverHidden, _text.CameraHidden);
                if (_room.PrimaryCamera() == null)
                    return Reject(index, Reasons.NoCamera, _text.NoCamera);
            }
            else if (!string.Equals(target, "away", StringComparison.Ordinal))
            {
                if (FindObject(target) == null)
                    return Reject(index, Reasons.UnknownTarget, _text.TargetNotFound(target));
            }

            if (!HoldInRange(step.HoldS))
                return Reject(index, Reasons.InvalidParam,
                    _text.HoldRange(Num(_config.MinHoldS), Num(_config.MaxHoldS)));

            normalized = Clean(step, StepTypes.Look, target: target);
            return null;
        }

        private RejectedStep ValidateEmote(PlanStep step, int index, out PlanStep normalized)
        {
            normalized = null;
            var emotion = Trim(step.Emotion);
            if (string.IsNullOrEmpty(emotion))
                return Reject(index, Reasons.InvalidParam, _text.EmoteEmotion);
            if (emotion.Length > 24)
                return Reject(index, Reasons.InvalidParam, _text.EmotionTooLong(24));
            if (step.Intensity.HasValue && (step.Intensity.Value < 0 || step.Intensity.Value > 1))
                return Reject(index, Reasons.InvalidParam, _text.IntensityRange);

            normalized = Clean(step, StepTypes.Emote, emotion: emotion);
            return null;
        }

        private RejectedStep ValidateSay(PlanStep step, int index, out PlanStep normalized)
        {
            normalized = null;
            var text = Trim(step.Text);
            if (string.IsNullOrEmpty(text))
                return Reject(index, Reasons.InvalidParam, _text.SayText);
            if (text.Length > _config.MaxTextLength)
                return Reject(index, Reasons.InvalidParam, _text.TextTooLong(_config.MaxTextLength));

            normalized = Clean(step, StepTypes.Say, text: text);
            return null;
        }

        private RejectedStep ValidateApproach(PlanStep step, int index, bool replace, bool approachSeen,
            DateTime now, out PlanStep normalized)
        {
            normalized = null;
            var camera = _room.PrimaryCamera();
            if (camera == null)
                return Reject(index, Reasons.NoCamera, _text.NoCamera);
            if (!HasApproachPoint(camera))
                return Reject(index, Reasons.NoCamera, _text.NoApproachPoint);
            if (_config.BystanderMode)
                return Reject(index, Reasons.ObserverHidden, _text.ApproachHidden);
            if (!_observerPresent)
                return Reject(index, Reasons.ObserverAbsent, _text.ObserverAbsent);
            if (InCameraCooldown(now))
                return Reject(index, Reasons.Cooldown, _text.ApproachCooldown);
            if (!replace && HasApproachPendingOrRunning())
                return Reject(index, Reasons.Cooldown, _text.ApproachPending);
            if (approachSeen)
                return Reject(index, Reasons.Cooldown, _text.ApproachDuplicate);
            if (!HoldInRange(step.HoldS))
                return Reject(index, Reasons.InvalidParam,
                    _text.HoldRange(Num(_config.MinHoldS), Num(_config.MaxHoldS)));

            normalized = Clean(step, StepTypes.ApproachCamera);
            return null;
        }

        private bool DurationInRange(double? minutes)
        {
            if (!minutes.HasValue) return true;
            return minutes.Value >= _config.MinDurationMin && minutes.Value <= _config.MaxDurationMin;
        }

        private bool HoldInRange(double? seconds)
        {
            if (!seconds.HasValue) return true;
            return seconds.Value >= _config.MinHoldS && seconds.Value <= _config.MaxHoldS;
        }

        private static PlanStep Clean(PlanStep step, string type, string target = null, string objectId = null,
            string verb = null, string at = null, string posture = null, string emotion = null, string text = null)
        {
            return new PlanStep
            {
                Type = type,
                Target = target,
                Object = objectId,
                Verb = verb,
                DurationMin = step.DurationMin,
                Posture = posture,
                At = at,
                HoldS = step.HoldS,
                Emotion = emotion,
                Intensity = step.Intensity,
                Symbol = step.Symbol,
                Text = text
            };
        }

        // -----------------------------------------------------------------
        // Expand a step into segments (spec section 6)
        // -----------------------------------------------------------------

        private void Expand(PlanStep step, DateTime at)
        {
            var segments = BuildSegments(step, PoseFromSelf(), at, true);
            _pending.AddRange(segments);
        }

        private List<Segment> BuildSegments(PlanStep step, Pose pose, DateTime at, bool forReal)
        {
            var segments = new List<Segment>();
            switch (NormalizeType(step.Type))
            {
                case StepTypes.GoTo: BuildGoTo(step, pose, segments); break;
                case StepTypes.Use: BuildUse(step, pose, segments); break;
                case StepTypes.Idle: BuildIdle(step, pose, segments); break;
                case StepTypes.Look: BuildLook(step, segments); break;
                case StepTypes.Emote: BuildEmote(step, segments); break;
                case StepTypes.Say: BuildSay(step, segments); break;
                case StepTypes.ApproachCamera: BuildApproach(step, pose, at, forReal, segments); break;
            }
            return segments;
        }

        private void BuildGoTo(PlanStep step, Pose pose, List<Segment> segments)
        {
            var target = Trim(step.Target);
            Destination dest;
            var zone = FindZone(target);
            var obj = FindObject(target);
            if (zone != null)
                dest = new Destination
                {
                    Key = null,
                    Zone = zone.Id,
                    Pos = null,
                    Label = zone.Label ?? zone.Id,
                    Posture = "standing"
                };
            else if (obj != null)
                dest = ObjectDestination(obj);
            else
                dest = CameraDestination(pose);

            if (dest == null) return;
            dest.Posture = "standing";
            bool same = SamePlace(pose, dest);
            segments.Add(MakeTravel(dest, same ? 1 : TravelSeconds(pose, dest), same,
                StepTypes.GoTo, TargetId(target), dest.Label));
        }

        private void BuildUse(PlanStep step, Pose pose, List<Segment> segments)
        {
            var obj = FindObject(Trim(step.Object));
            var aff = FindAffordance(obj, Trim(step.Verb));
            if (obj == null || aff == null) return;

            var label = obj.Label ?? obj.Id;
            var dest = AffordanceDestination(obj, aff, label);
            if (!SamePlace(pose, dest))
                segments.Add(MakeTravel(dest, TravelSeconds(pose, dest), true, StepTypes.Use, obj.Id, label));

            double minutes = step.DurationMin ?? aff.DefaultDurationMin ?? _config.DefaultUseMin;
            segments.Add(new Segment
            {
                Kind = SegKinds.Use,
                StepType = StepTypes.Use,
                Verb = aff.Verb,
                ObjectId = obj.Id,
                Label = label,
                Seconds = minutes * 60,
                Interruptible = true,
                StepMinutes = minutes,
                HasPose = true,
                ToAnchorKey = dest.Key,
                ToZone = dest.Zone,
                ToPos = CopyPos(dest.Pos),
                ToPosture = dest.Posture,
                SetsObject = obj.Id,
                Sets = CopyDictionary(aff.Sets)
            });
        }

        private void BuildIdle(PlanStep step, Pose pose, List<Segment> segments)
        {
            var posture = NormalizePosture(step.Posture) ?? "stand";
            var at = Trim(step.At);
            var label = CurrentPlaceLabel(pose);
            Destination dest = null;

            if (posture == "stand")
            {
                var obj = FindObject(at);
                var zone = FindZone(at);
                if (obj != null)
                {
                    dest = ObjectDestination(obj);
                    dest.Posture = "standing";
                    label = dest.Label;
                }
                else if (zone != null)
                {
                    dest = new Destination
                    {
                        Key = null,
                        Zone = zone.Id,
                        Pos = null,
                        Label = zone.Label ?? zone.Id,
                        Posture = "standing"
                    };
                    label = dest.Label;
                }
                else if (string.IsNullOrEmpty(at))
                {
                    dest = new Destination
                    {
                        Key = pose.Key,
                        Zone = pose.Zone,
                        Pos = CopyPos(pose.Pos),
                        Label = label,
                        Posture = "standing"
                    };
                }
            }
            else
            {
                var obj = FindObject(at);
                var aff = FindAffordance(obj, posture);
                if (obj != null && aff != null)
                {
                    dest = AffordanceDestination(obj, aff, obj.Label ?? obj.Id);
                    dest.Posture = PostureOf(posture);
                    label = dest.Label;
                }
            }

            if (dest == null) return;
            if (!SamePlace(pose, dest))
                segments.Add(MakeTravel(dest, TravelSeconds(pose, dest), true, StepTypes.Idle,
                    at ?? CurrentPlaceId(pose), label));

            double minutes = step.DurationMin ?? _config.DefaultIdleMin;
            segments.Add(new Segment
            {
                Kind = SegKinds.Idle,
                StepType = StepTypes.Idle,
                Verb = "idle",
                ObjectId = posture == "stand" && string.IsNullOrEmpty(at) ? CurrentPlaceId(pose) : at,
                Label = label,
                Seconds = minutes * 60,
                Interruptible = true,
                StepMinutes = minutes,
                HasPose = true,
                ToAnchorKey = dest.Key,
                ToZone = dest.Zone,
                ToPos = CopyPos(dest.Pos),
                ToPosture = dest.Posture
            });
        }

        private void BuildLook(PlanStep step, List<Segment> segments)
        {
            var target = Trim(step.Target);
            segments.Add(new Segment
            {
                Kind = SegKinds.Look,
                StepType = StepTypes.Look,
                Verb = "look",
                ObjectId = target,
                Label = target,
                Seconds = step.HoldS ?? _config.DefaultLookS,
                Interruptible = true,
                Gaze = target
            });
        }

        private void BuildEmote(PlanStep step, List<Segment> segments)
        {
            segments.Add(new Segment
            {
                Kind = SegKinds.Emote,
                StepType = StepTypes.Emote,
                Verb = "emote",
                Emotion = Trim(step.Emotion),
                Intensity = step.Intensity,
                Seconds = 0,
                Interruptible = true
            });
        }

        private static void BuildSay(PlanStep step, List<Segment> segments)
        {
            segments.Add(new Segment
            {
                Kind = SegKinds.Say,
                StepType = StepTypes.Say,
                Verb = "say",
                SayText = Trim(step.Text),
                Seconds = 0,
                Interruptible = true
            });
        }

        private void BuildApproach(PlanStep step, Pose pose, DateTime at, bool forReal, List<Segment> segments)
        {
            if (_config.BystanderMode || !_observerPresent)
            {
                if (forReal) _log.Add(at, "auto", _text.ApproachCancelled);
                return;
            }

            var camera = _room.PrimaryCamera();
            if (camera == null || !HasApproachPoint(camera)) return;
            var dest = CameraDestination(pose);
            if (!SamePlace(pose, dest))
                segments.Add(MakeTravel(dest, TravelSeconds(pose, dest), true,
                    StepTypes.ApproachCamera, camera.Id, camera.Id));

            segments.Add(new Segment
            {
                Kind = SegKinds.ApproachHold,
                StepType = StepTypes.ApproachCamera,
                Verb = "approach_camera",
                ObjectId = camera.Id,
                Label = camera.Id,
                Seconds = step.HoldS ?? _config.DefaultHoldS,
                Interruptible = false,
                Gaze = "camera",
                MarksCameraApproach = true
            });
        }

        private static Segment MakeTravel(Destination dest, double seconds, bool silent,
            string stepType, string objectId, string label)
        {
            return new Segment
            {
                Kind = SegKinds.Travel,
                StepType = stepType,
                Verb = "go_to",
                ObjectId = objectId,
                Label = label,
                Seconds = seconds,
                Interruptible = false,
                Silent = silent,
                HasPose = true,
                ToAnchorKey = dest.Key,
                ToZone = dest.Zone,
                ToPos = CopyPos(dest.Pos),
                ToPosture = dest.Posture
            };
        }

        private string TargetId(string target)
        {
            var camera = _room.PrimaryCamera();
            if (camera != null && string.Equals(target, "camera", StringComparison.Ordinal))
                return camera.Id;
            return target;
        }

        private static bool HasApproachPoint(CameraDef camera)
        {
            return camera != null && camera.ApproachAnchor != null && camera.ApproachAnchor.Pos != null
                && camera.ApproachAnchor.Pos.Length == 3;
        }

        private static Dictionary<string, string> CopyDictionary(Dictionary<string, string> source)
        {
            if (source == null) return null;
            return new Dictionary<string, string>(source, StringComparer.Ordinal);
        }
    }
}
