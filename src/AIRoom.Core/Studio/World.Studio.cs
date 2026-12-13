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
            public StudioBindings Bindings;
            public string GoalTarget;
            public string Holder = "desk";
            public StudioMotion Motion;
            public bool Paused => Motion?.ReservesHand == true;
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
            world._studio = new StudioTrack
            {
                SessionId = sessionId,
                Bindings = world.BindStudio(scene, rig ?? new StudioRig())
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
                Arm = s.Motion?.Sample(_cursor, s.Holder == "hand"),
                Reservations = s.Motion?.Reservations ?? Array.Empty<string>(),
                Holder = s.Holder, Fill = StudioFill(s.Bindings.OnlyCup), DrinkStatus = DrinkStatus(s.Bindings.OnlyCup),
                Targets = DescribeTargets(),
                Recent = _log.Recent(_config.RecentLogCount, _cursor)
            };
            if (_current != null)
            {
                long duration = (long)(_current.Segment.Seconds * 1000);
                result.Goal = new StudioGoal
                {
                    Id = s.GoalId, Verb = StudioGoalVerb(), Target = s.GoalTarget,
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
            var bindings = _studio.Bindings;
            var options = new List<StudioChoice>();
            if (_current == null)
            {
                foreach (var id in bindings.Work.Keys)
                    options.Add(new StudioChoice { Kind = "start", Verb = "work", Target = id });
                options.Add(new StudioChoice { Kind = "start", Verb = "rest", Target = bindings.Seat });
            }
            else
            {
                options.Add(new StudioChoice { Kind = "continue" });
                if (_studio.Action == null)
                {
                    foreach (var id in bindings.Attention)
                        options.Add(new StudioChoice { Kind = "act", Verb = "look", Target = id });
                    foreach (var id in bindings.Drinks.Keys)
                        if (DrinkStatus(id) == "available")
                            options.Add(new StudioChoice { Kind = "act", Verb = "drink", Target = id });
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
                if (choice.Kind == "act" && choice.Verb == "drink" && choice.Target != null &&
                    s.Bindings.Drinks.ContainsKey(choice.Target) && choice.ActionId == null)
                    return RejectChoice(DrinkStatus(choice.Target));
                return RejectChoice("invalid_choice");
            }

            string number = s.NextId.ToString(CultureInfo.InvariantCulture);
            switch (choice.Kind)
            {
                case "start":
                    StartGoal(choice.Verb, choice.Target, "g" + number, notes);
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

        private void StartGoal(string verb, string target, string id, List<Action> notes)
        {
            var step = verb == "work"
                ? new PlanStep { Type = StepTypes.Use, Object = target, Verb = _studio.Bindings.Work[target], DurationMin = 1 }
                : new PlanStep { Type = StepTypes.Idle, At = target, Posture = "sit", DurationMin = 0.5 };
            var segments = BuildSegments(step, PoseFromSelf(), _cursor, true);
            if (segments.Count != 1 || segments[0].Kind == SegKinds.Travel)
                throw new InvalidOperationException("Studio requires a stationary desk goal.");
            var segment = segments[0];
            segment.Gaze = verb == "work" ? target : null;
            _studio.GoalTarget = target;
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
            _studio.GoalTarget = null;
            FinishSegment(goal, interrupted, notes);
        }

        private void StartOverlay(StudioChoice choice, string id, List<Action> notes)
        {
            _studio.Motion = choice.Verb == "look" ? StudioMotion.Look(_cursor)
                : StudioMotion.Drink(_cursor, _studio.Bindings.Drinks[choice.Target]);
            _studio.Action = new StudioAction
            {
                Id = id, Verb = choice.Verb, Target = choice.Target, StartedAt = _cursor
            };
            _studio.Motion.Describe(_studio.Action);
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
            _studio.Motion = null;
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
