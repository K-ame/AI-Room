using AIRoom.Core;
using AIRoom.Editing;

namespace AIRoom.Workbench;

/// <summary>Exercise real capabilities on a private snapshot with an independent clock.</summary>
public static class Rehearsal
{
    public sealed class Report
    {
        public StudioObservation Before { get; init; }
        public List<StudioObservation> Checkpoints { get; } = new();
        public StudioObservation After { get; set; }
    }

    public static Report Run(ProjectSnapshot project, string verb = null, string target = null)
    {
        var clock = new ManualClock(DateTime.UnixEpoch);
        var world = World.CreateStudio(project.Room, project.Scene, "rehearsal", clock);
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
        var report = new Report { Before = before, After = before };
        if (onlyGoal) return report;
        var options = before.Options.Where(x => x.Kind == "act" && Matches(x));
        var act = options.FirstOrDefault(x => x.Verb == "drink") ?? options.FirstOrDefault();
        if (act == null)
        {
            if (verb != null || target != null)
                throw new ArgumentException("The requested action is unavailable. Inspect the default rehearsal targets.");
            return report;
        }

        var frame = Submit(before, act);
        while (frame.Action != null)
        {
            report.Checkpoints.Add(frame);
            if (frame.Action.NextAt <= clock.Now || report.Checkpoints.Count > 32)
                throw new InvalidOperationException("Non-advancing action in rehearsal.");
            clock.Now = frame.Action.NextAt;
            frame = world.ObserveStudio();
        }
        report.After = frame;
        return report;
    }
}
