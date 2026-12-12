using System;
using System.Collections.Generic;
using System.Globalization;

namespace AIRoom.Core
{
    public sealed partial class World
    {
        // A studio session has one real primary segment in _current. A short overlay
        // never enters the regular queue or the old end-of-segment effect path.
        private sealed class StudioTrack
        {
            public string SessionId;
            public string GoalId;
            public StudioAction Action;
            public StudioAction LastAction;
            public StudioReach Reach;
            public string Holder = "desk";
            public bool Paused => Action?.Verb == "drink";
            public long NextId = 1;
            public readonly Queue<StudioReplay> History = new Queue<StudioReplay>();
        }

        private StudioTrack _studio;

        public static World CreateStudio(RoomDefinition room, SceneDefinition scene, string sessionId,
            IClock clock = null, WorldConfig config = null, StudioRig rig = null)
        {
            if (string.IsNullOrWhiteSpace(sessionId) || !IsValidPlanId(sessionId))
                throw new ArgumentException("Invalid studio session id.", nameof(sessionId));
            var world = new World(room, config, clock);
            var work = FindAffordance(world.FindObject("desk_pc"), "use");
            var sit = FindAffordance(world.FindObject("desk_chair"), "sit");
            var cup = world.FindObject("cup_01");
            var drink = FindAffordance(cup, "drink");
            if (world._self.AnchorKey != "desk_chair/seat" || world._self.Posture != "sitting" ||
                work == null || work.Anchor != "desk_chair/seat" || work.Sets?.Count > 0 ||
                sit == null || sit.Anchor != "seat" || drink == null || drink.Anchor != work.Anchor ||
                drink.Sets == null || drink.Sets.Count != 1 ||
                !drink.Sets.TryGetValue("fill", out var fill) || fill != "empty" ||
                !world.TryFindAnchor(work.Anchor, out _, out var seat) ||
                world.FindObject("window_01") == null)
                throw new ArgumentException("Studio requires the studio_01 desk, seat, cup and window.", nameof(room));
            foreach (var issue in SceneValidator.Validate(scene, room))
                if (issue.Severity == SceneIssueSeverity.Error) throw new ArgumentException(issue.Message, nameof(scene));
            world._studio = new StudioTrack
            {
                SessionId = sessionId,
                Reach = new StudioReach(scene, cup.Node, seat.Pos, rig ?? new StudioRig())
            };
            return world;
        }

        public StudioObservation ObserveStudio()
        {
            var notes = new List<Action>();
            StudioObservation observation;
            lock (_lock)
            {
                RequireStudio();
                AdvanceTo(_clock.Now, notes);
                observation = ReadStudio();
            }
            Dispatch(notes);
            return observation;
        }

        private void RequireStudio()
        {
            if (_studio == null) throw new InvalidOperationException("This is not a studio session.");
        }

        private string StudioGoalVerb() => _current == null ? null :
            (_current.Segment.Kind == SegKinds.Use ? "work" : "rest");

        private StudioObservation ReadStudio()
        {
            var s = _studio;
            var result = new StudioObservation
            {
                SessionId = s.SessionId, Revision = _revision, NextRequestId = s.NextId, At = _cursor,
                Gaze = _self.Gaze, Action = s.Action?.Copy(), LastAction = s.LastAction?.Copy(),
                Holder = s.Holder, Fill = StudioFill(), DrinkStatus = DrinkStatus(),
                Recent = _log.Recent(_config.RecentLogCount, _cursor)
            };
            if (_current != null)
            {
                long duration = (long)(_current.Segment.Seconds * 1000);
                result.Goal = new StudioGoal
                {
                    Id = s.GoalId, Verb = StudioGoalVerb(),
                    DurationMs = duration, Paused = s.Paused,
                    ProgressMs = (duration * TimeSpan.TicksPerMillisecond - (_current.End - _cursor).Ticks)
                        / TimeSpan.TicksPerMillisecond
                };
            }
            result.Options = StudioOptions();
            return result;
        }

        private List<StudioChoice> StudioOptions()
        {
            var options = new List<StudioChoice>();
            if (_current == null)
            {
                options.Add(new StudioChoice { Kind = "start", Verb = "work", Target = "desk_pc" });
                options.Add(new StudioChoice { Kind = "start", Verb = "rest", Target = "desk_chair" });
            }
            else
            {
                options.Add(new StudioChoice { Kind = "continue" });
                if (_studio.Action == null)
                {
                    options.Add(new StudioChoice { Kind = "act", Verb = "look", Target = "window_01" });
                    if (DrinkStatus() == "available")
                        options.Add(new StudioChoice { Kind = "act", Verb = "drink", Target = "cup_01" });
                    options.Add(new StudioChoice { Kind = "abandon" });
                }
                else if (_studio.Action.Phase != "recover")
                    options.Add(new StudioChoice { Kind = "cancel", ActionId = _studio.Action.Id });
            }
            options.Add(new StudioChoice { Kind = "defer" });
            return options;
        }

        public StudioReceipt DecideStudio(StudioRequest request)
        {
            var notes = new List<Action>();
            StudioReceipt receipt;
            lock (_lock)
            {
                RequireStudio();
                AdvanceTo(_clock.Now, notes);
                receipt = ApplyDecision(request, notes);
            }
            Dispatch(notes);
            return receipt;
        }

        private StudioReceipt ApplyDecision(StudioRequest request, List<Action> notes)
        {
            var s = _studio;
            StudioReceipt RejectChoice(string reason) => new StudioReceipt
            {
                Reason = reason, RequestId = request?.RequestId ?? 0, Revision = _revision
            };
            if (request?.Choice == null || request.RequestId < 1) return RejectChoice("invalid_request");
            if (request.SessionId != s.SessionId) return RejectChoice("wrong_session");
            var choice = request.Choice.Copy();
            if (request.RequestId < s.NextId)
            {
                foreach (var prior in s.History)
                {
                    if (prior.Receipt.RequestId != request.RequestId) continue;
                    return prior.GoalId == request.GoalId && prior.Choice.Matches(choice)
                        ? prior.Receipt.Copy() : RejectChoice("id_conflict");
                }
                return RejectChoice("expired");
            }
            if (request.RequestId != s.NextId) return RejectChoice("out_of_order");
            if (request.IfRevision != _revision) return RejectChoice(Reasons.StaleObserve);
            if (request.GoalId != s.GoalId) return RejectChoice("wrong_goal");
            if (!StudioOptions().Exists(option => option.Matches(choice)))
            {
                if (choice.Kind == "act" && s.Action != null) return RejectChoice("busy");
                if (choice.Kind == "act" && choice.Verb == "drink" && choice.Target == "cup_01" &&
                    choice.ActionId == null) return RejectChoice(DrinkStatus());
                return RejectChoice("invalid_choice");
            }

            string number = s.NextId.ToString(CultureInfo.InvariantCulture);
            switch (choice.Kind)
            {
                case "start":
                    StartGoal(choice.Verb, "g" + number, notes);
                    break;
                case "act":
                    StartOverlay(choice, "a" + number, notes);
                    break;
                case "cancel":
                    CancelOverlay("cancelled", notes);
                    break;
                case "abandon":
                    FinishGoal(true, notes);
                    break;
            }

            BumpRevision();
            var accepted = new StudioReceipt
            {
                RequestId = s.NextId++, Accepted = true, Revision = _revision,
                GoalId = s.GoalId ?? request.GoalId, ActionId = s.Action?.Id ?? choice.ActionId
            };
            s.History.Enqueue(new StudioReplay { GoalId = request.GoalId, Choice = choice, Receipt = accepted.Copy() });
            if (s.History.Count > MaxCachedPlanResults) s.History.Dequeue();
            return accepted;
        }

        private void StartGoal(string verb, string id, List<Action> notes)
        {
            var step = verb == "work"
                ? new PlanStep { Type = StepTypes.Use, Object = "desk_pc", Verb = "use", DurationMin = 1 }
                : new PlanStep { Type = StepTypes.Idle, At = "desk_chair", Posture = "sit", DurationMin = 0.5 };
            var segments = BuildSegments(step, PoseFromSelf(), _cursor, true);
            if (segments.Count != 1 || segments[0].Kind == SegKinds.Travel)
                throw new InvalidOperationException("Studio requires a stationary desk goal.");
            var segment = segments[0];
            segment.Gaze = verb == "work" ? "desk_pc" : null;
            _studio.GoalId = id;
            _current = new ActiveSegment { Segment = segment, Start = _cursor, End = _cursor.AddSeconds(segment.Seconds) };
            ApplySegmentStart(_current, notes);
        }

        private void FinishGoal(bool interrupted, List<Action> notes)
        {
            if (_studio.Action != null) EndOverlay("goal_ended", notes);
            var goal = _current;
            if (interrupted) goal.End = _cursor;
            _current = null;
            _studio.GoalId = null;
            FinishSegment(goal, interrupted, notes);
        }

        private void StartOverlay(StudioChoice choice, string id, List<Action> notes)
        {
            _studio.Action = new StudioAction
            {
                Id = id, Verb = choice.Verb, Target = choice.Target,
                Phase = choice.Verb == "look" ? "look" : "reach", StartedAt = _cursor,
                NextAt = _cursor.AddMilliseconds(choice.Verb == "look" ? 3000 : 600)
            };
            _self.Gaze = choice.Target;
            NotifyGazeChanged(notes, _self.Gaze);
        }

        private void EndOverlay(string outcome, List<Action> notes)
        {
            var action = _studio.Action;
            action.Phase = "done";
            action.Outcome = outcome;
            action.NextAt = _cursor;
            _studio.LastAction = action;
            _studio.Action = null;
            _self.Gaze = _current.Segment.Gaze;
            NotifyGazeChanged(notes, _self.Gaze);
            BumpRevision();
        }

        private void AdvanceStudio(DateTime now, List<Action> notes)
        {
            while (_current != null)
            {
                var action = _studio.Action;
                bool actionFirst = action != null && (_studio.Paused || action.NextAt <= _current.End);
                DateTime next = actionFirst ? action.NextAt : _current.End;
                // Preserve the remaining active time, even if a sip outlasts the goal's old deadline.
                if (_studio.Paused) _current.End += (next > now ? now : next) - _cursor;
                if (next > now) break;
                _cursor = next;
                if (actionFirst) AdvanceOverlay(action, notes);
                else FinishGoal(false, notes);
            }
            _cursor = now;
        }
    }
}
