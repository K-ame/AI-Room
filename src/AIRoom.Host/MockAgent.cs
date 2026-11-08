using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Host
{
    /// <summary>
    /// Demo-only agent (host-api section 9). It only uses World.Observe and World.Plan, and its
    /// decisions come from a seeded Random so a run can be reproduced.
    /// </summary>
    internal sealed class MockAgent
    {
        private const int WakeMinutes = 10;
        private static readonly string[] Emotions = { "calm", "content", "curious", "tired", "cheerful", "thoughtful" };

        private readonly World _world;
        private readonly Random _random;
        private DateTime _nextWake;

        public MockAgent(World world, int? seed, DateTime start)
        {
            _world = world;
            _random = seed.HasValue ? new Random(seed.Value) : new Random();
            _nextWake = start;
        }

        public void Tick(DateTime now)
        {
            if (now < _nextWake) return;
            _nextWake = now.AddMinutes(WakeMinutes);

            var observe = _world.Observe();
            if (observe.Self.Activity != null) return;
            if (observe.Self.Queued != null && observe.Self.Queued.Count > 0) return;

            var candidates = new List<KeyValuePair<string, string>>();
            foreach (var obj in observe.Nearby)
            {
                foreach (var verb in obj.Can)
                    candidates.Add(new KeyValuePair<string, string>(obj.Id, verb));
            }

            var steps = new List<PlanStep>();
            int wanted = _random.Next(1, 4);
            for (int i = 0; i < wanted; i++)
            {
                if (candidates.Count == 0 || _random.NextDouble() < 0.15)
                    steps.Add(new PlanStep { Type = StepTypes.Emote, Emotion = Emotions[_random.Next(Emotions.Length)] });
                else
                    steps.Add(ChooseActivity(candidates));
            }

            if (steps.Count < _world.Config.MaxStepsPerPlan &&
                observe.Observer != null && observe.Observer.Present &&
                observe.Camera != null && observe.Camera.Approachable &&
                _random.NextDouble() < 0.02)
            {
                steps.Add(new PlanStep { Type = StepTypes.ApproachCamera, HoldS = 3 });
            }

            if (steps.Count == 0) return;
            _world.Plan(new PlanRequest { Steps = steps, Replace = false });
        }

        private PlanStep ChooseActivity(List<KeyValuePair<string, string>> candidates)
        {
            var choice = candidates[_random.Next(candidates.Count)];
            double minutes = 10 + _random.NextDouble() * 30;

            if (choice.Value == "sit" || choice.Value == "lie" || choice.Value == "lean")
                return new PlanStep
                {
                    Type = StepTypes.Idle,
                    Posture = choice.Value,
                    At = choice.Key,
                    DurationMin = minutes
                };

            return new PlanStep
            {
                Type = StepTypes.Use,
                Object = choice.Key,
                Verb = choice.Value,
                DurationMin = minutes
            };
        }
    }
}
