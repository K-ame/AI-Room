using AIRoom.Core;
using AIRoom.Editing;

namespace AIRoom.Workbench;

/// <summary>Exercise real capabilities on a private snapshot with an independent clock.</summary>
public static class Rehearsal
{
    public sealed record Sample(int TimeMs, string Phase, string Gaze, string Holder, string Fill, StudioArmPose Arm);

    public sealed class Report
    {
        public StudioChoice Choice { get; init; }
        public StudioObservation Before { get; init; }
        public List<StudioObservation> Checkpoints { get; } = new();
        public StudioObservation After { get; set; }
        public int DurationMs => (int)(After.At - Before.At).TotalMilliseconds;
        public List<Sample> Samples { get; } = new();
    }

    public static Report Run(ProjectSnapshot project, string verb = null, string target = null,
        StudioRig rig = null, int? sampleMs = null)
    {
        if (sampleMs is < 20 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(sampleMs), "Choose an interval from 20 to 1000 ms.");
        var clock = new ManualClock(DateTime.UnixEpoch);
        var world = World.CreateStudio(project.Room, project.Scene, "rehearsal", clock, rig: rig);
        StudioObservation Submit(StudioObservation view, StudioChoice choice)
        {
            var receipt = world.DecideStudio(new StudioRequest
            {
                SessionId = view.SessionId, IfRevision = view.Revision, RequestId = view.NextRequestId,
                GoalId = view.Goal?.Id, Choice = choice
            });
            if (!receipt.Accepted) throw new InvalidOperationException(receipt.Reason);
            return world.ObserveStudio();
        }

        var opening = world.ObserveStudio();
        bool Matches(StudioChoice choice) => (target == null || choice.Target == target) &&
            (verb == null || choice.Verb == verb);
        var start = opening.Options.FirstOrDefault(x => x.Kind == "start" && Matches(x));
        bool onlyGoal = start != null && (verb != null || target != null);
        start ??= opening.Options.First(x => x.Kind == "start");
        var before = Submit(opening, start);
        var options = before.Options.Where(x => x.Kind == "act" && Matches(x));
        var act = onlyGoal ? null : options.FirstOrDefault(x => x.Verb == "drink") ?? options.FirstOrDefault();
        bool unavailable = !onlyGoal && act == null && (verb != null || target != null);
        var report = new Report { Choice = unavailable ? null : act ?? start, Before = before, After = before };
        if (unavailable) return report;
        if (act == null)
        {
            report.Checkpoints.Add(before);
            clock.Now = before.At.AddMilliseconds(before.Goal.DurationMs);
            report.After = world.ObserveStudio();
            return report;
        }

        void Record(StudioObservation view)
        {
            if (!sampleMs.HasValue) return;
            int time = (int)(view.At - before.At).TotalMilliseconds;
            var prop = view.Targets.FirstOrDefault(t => t.Verb == "drink" && t.Id == act.Target);
            report.Samples.Add(new Sample(time, view.Action?.Phase ?? "done", view.Gaze, view.Holder, prop?.Fill, view.Arm));
        }

        var frame = Submit(before, act);
        DateTime tick = before.At;
        while (frame.Action != null)
        {
            report.Checkpoints.Add(frame);
            var deadline = frame.Action.NextAt;
            if (deadline <= clock.Now || report.Checkpoints.Count > 32)
                throw new InvalidOperationException("Non-advancing action in rehearsal.");
            Record(frame);
            // Always include exact contacts even when the sample grid misses them.
            if (sampleMs.HasValue)
            {
                if (tick == clock.Now) tick = tick.AddMilliseconds(sampleMs.Value);
                while (tick < deadline)
                {
                    if (report.Samples.Count >= 512) throw new InvalidOperationException("Sample limit exceeded.");
                    clock.Now = tick;
                    Record(world.ObserveStudio());
                    tick = tick.AddMilliseconds(sampleMs.Value);
                }
            }
            clock.Now = deadline;
            frame = world.ObserveStudio();
        }
        Record(frame);
        report.After = frame;
        return report;
    }
}
