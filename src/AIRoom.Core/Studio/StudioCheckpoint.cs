using System;
using System.Collections.Generic;

namespace AIRoom.Core
{
    /// <summary>Separate from the player snapshot. No serialized segments, mutable
    /// world objects or precomputed contact coordinates are trusted on restore.</summary>
    public sealed class StudioCheckpoint
    {
        public const string Current = "airoom.studio/1";
        public string Schema { get; set; }
        public string RoomId { get; set; }
        public string SessionId { get; set; }
        public long Revision { get; set; }
        public long NextRequestId { get; set; }
        public string GoalId { get; set; }
        public string GoalTarget { get; set; }
        public string GoalVerb { get; set; }
        public long RemainingTicks { get; set; }
        public StudioAction Action { get; set; }
        public StudioAction LastAction { get; set; }
        public Dictionary<string, string> Fills { get; set; }
        public string Fill { get; set; }
        public List<StudioReplay> History { get; set; }
        public List<LifeLogEntry> Log { get; set; }
    }

    public sealed partial class World
    {
        public StudioCheckpoint ExportStudioCheckpoint()
        {
            var notes = new List<Action>();
            StudioCheckpoint result;
            lock (_lock)
            {
                RequireStudio();
                AdvanceTo(_clock.Now, notes);
                result = new StudioCheckpoint
                {
                    Schema = StudioCheckpoint.Current, RoomId = _room.Id, SessionId = _studio.SessionId,
                    Revision = _revision, NextRequestId = _studio.NextId,
                    GoalId = _studio.GoalId, GoalVerb = StudioGoalVerb(), GoalTarget = _studio.GoalTarget,
                    RemainingTicks = _current == null ? 0 : (_current.End - _cursor).Ticks,
                    Action = _studio.Action?.Copy(), LastAction = _studio.LastAction?.Copy(),
                    Fill = StudioFill(_studio.Bindings.OnlyCup), Fills = new Dictionary<string, string>(), Log = CloneLog(_log.All()), History = new List<StudioReplay>()
                };
                foreach (var id in _studio.Bindings.Drinks.Keys) result.Fills.Add(id, StudioFill(id));
                foreach (var entry in _studio.History) result.History.Add(CopyReplay(entry));
            }
            Dispatch(notes);
            return result;
        }

        private static StudioReplay CopyReplay(StudioReplay entry) => new StudioReplay
        {
            GoalId = entry.GoalId, Choice = entry.Choice.Copy(), Receipt = entry.Receipt.Copy()
        };

        public static World RestoreStudio(RoomDefinition room, SceneDefinition scene, StudioCheckpoint saved,
            IClock clock = null, WorldConfig config = null, StudioRig rig = null)
        {
            if (saved == null || saved.Schema != StudioCheckpoint.Current || saved.RoomId != room.Id ||
                saved.Revision < 0 || saved.Revision == long.MaxValue || saved.NextRequestId < 1 ||
                saved.NextRequestId == long.MaxValue || saved.History == null || saved.Log == null ||
                saved.History.Count != Math.Min(MaxCachedPlanResults, saved.NextRequestId - 1))
                throw new ArgumentException("Invalid studio checkpoint.");
            var world = CreateStudio(room, scene, saved.SessionId, clock, config, rig);
            var track = world._studio;
            long id = saved.NextRequestId - saved.History.Count;
            foreach (var entry in saved.History)
            {
                if (entry?.Choice == null || entry.Receipt == null || !entry.Receipt.Accepted ||
                    entry.Receipt.RequestId != id++ || entry.Receipt.Revision > saved.Revision)
                    throw new ArgumentException("Invalid studio receipt history.");
                track.History.Enqueue(CopyReplay(entry));
            }
            var bindings = track.Bindings;
            if (saved.Fills == null && bindings.OnlyCup == null || saved.Fills != null &&
                saved.Fills.Count != bindings.Drinks.Count)
                throw new ArgumentException("Cup bindings changed.");
            foreach (var cup in bindings.Drinks.Keys)
            {
                string fill = saved.Fill;
                if (saved.Fills != null && !saved.Fills.TryGetValue(cup, out fill))
                    throw new ArgumentException("Missing studio cup.");
                var original = world.StudioFill(cup);
                if (fill != original && !(original == "half" && fill == "empty"))
                    throw new ArgumentException("Invalid cup state.");
                world._objectStates[cup]["fill"] = fill;
            }
            if (saved.GoalId != null)
            {
                string target = saved.GoalTarget;
                if (target == null && saved.Fills == null)
                {
                    // Legacy v1 checkpoints did not need a target in a single-desk room.
                    if (saved.GoalVerb == "rest") target = bindings.Seat;
                    else if (bindings.Work.Count == 1)
                        foreach (var key in bindings.Work.Keys) target = key;
                }
                if (target == null || !world.StudioOptions().Exists(option => option.Kind == "start" &&
                    option.Verb == saved.GoalVerb && option.Target == target))
                    throw new ArgumentException("Invalid studio goal.");
                world.StartGoal(saved.GoalVerb, target, saved.GoalId, new List<Action>());
                var active = world._current;
                if (saved.RemainingTicks <= 0 || saved.RemainingTicks > (active.End - active.Start).Ticks)
                    throw new ArgumentException("Invalid remaining goal time.");
                active.End = world._cursor.AddTicks(saved.RemainingTicks);
                active.Start = active.End.AddSeconds(-active.Segment.Seconds);
            }
            else if (saved.Action != null || saved.RemainingTicks != 0 || saved.GoalVerb != null || saved.GoalTarget != null)
                throw new ArgumentException("Orphaned studio action.");

            // The support point is reserved for the whole action. Never advance
            // through downtime and never run the sip transition during recovery.
            track.LastAction = (saved.Action ?? saved.LastAction)?.Copy();
            if (saved.Action != null)
            {
                track.LastAction.Phase = "done";
                track.LastAction.Outcome = "recovered";
                track.LastAction.NextAt = world._cursor;
            }
            track.NextId = saved.NextRequestId;
            world._log.Load(CloneLog(saved.Log));
            world._revision = saved.Revision + 1;
            return world;
        }
    }
}
