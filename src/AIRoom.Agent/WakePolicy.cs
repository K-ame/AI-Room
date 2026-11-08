using System;
using System.Text.Json.Nodes;

namespace AIRoom.Agent
{
    /// <summary>
    /// The sleep half of the client contract. The Host's next_wake_hint_min is the
    /// authority; a fixed grid is only a cap. Pure functions so this can be tested
    /// without a clock or a model.
    /// </summary>
    public static class WakePolicy
    {
        /// <param name="hint">The latest next_wake_hint_min from observe or plan.</param>
        /// <param name="idleWakes">How many consecutive wakes ended idle without an accepted plan.</param>
        /// <param name="failures">Consecutive failed wakes (room or model unavailable).</param>
        public static int SleepMinutes(int hint, int minSleep, int maxSleep, int defaultSleep,
            bool idle, bool acceptedPlan, int idleWakes, int failures)
        {
            if (minSleep < 1) minSleep = 1;
            if (maxSleep < minSleep) maxSleep = minSleep;

            // The hint is the authority: it is the moment the room expects to be
            // looked at again. A failure may push the retry later, but nothing
            // may make the client wake earlier than the hint.
            bool hasHint = hint > 0;
            int selected = hasHint ? hint : defaultSleep;
            if (selected < minSleep) selected = minSleep;
            if (selected > maxSleep) selected = maxSleep;

            // An idle room with nothing planned and no hint is the one case where
            // waking more often cannot help; back off rather than burn tokens.
            if (!hasHint && idle && !acceptedPlan && idleWakes > 0)
            {
                int factor = 1 << Math.Min(idleWakes, 3);
                selected = Math.Min(maxSleep, selected * factor);
            }

            if (failures > 0 && !acceptedPlan)
            {
                // 5/10/20/40 minutes; a hint later than that still wins.
                int retry = Math.Min(maxSleep, 5 * (1 << Math.Min(Math.Max(failures - 1, 0), 3)));
                if (retry > selected) selected = retry;
            }

            return Math.Max(minSleep, selected);
        }

        public static bool IsIdle(JsonObject observe)
        {
            if (observe == null) return false;
            var self = observe["self"] as JsonObject;
            if (self == null) return true;
            if (self["activity"] != null) return false;
            var queued = self["queued"] as JsonArray;
            return queued == null || queued.Count == 0;
        }
    }
}
