using System;
using System.Collections.Generic;
using System.Numerics;

namespace AIRoom.Core
{
    /// <summary>Resolve authored capabilities once per immutable studio session.
    /// No sample ids, guessed nearest props or model-supplied scene paths.</summary>
    internal sealed class StudioBindings
    {
        public readonly string Seat;
        public readonly Dictionary<string, string> Work = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly List<string> Attention = new List<string>();
        public readonly Dictionary<string, StudioReach> Drinks = new Dictionary<string, StudioReach>(StringComparer.Ordinal);
        public string OnlyCup
        {
            get
            {
                if (Drinks.Count == 1)
                    foreach (var key in Drinks.Keys) return key;
                return null;
            }
        }

        public StudioBindings(string seat) { Seat = seat; }
    }

    public sealed partial class World
    {
        private StudioBindings BindStudio(SceneDefinition scene, StudioRig rig)
        {
            foreach (var issue in SceneValidator.Validate(scene, _room))
                if (issue.Severity == SceneIssueSeverity.Error) throw new ArgumentException(issue.Message, nameof(scene));
            string key = _self.AnchorKey;
            if (_self.Posture != "sitting" || !TryFindAnchor(key, out var owner, out var seat) ||
                !(FindAffordance(owner, "sit") is AffordanceDef sit) || AffordanceAnchorKey(owner, sit) != key)
                throw new ArgumentException("Studio needs a seated start anchor with a matching sit affordance.");

            var space = new StudioSpace(scene);
            if (!string.IsNullOrEmpty(owner.Node) && !space.Visible(owner.Node))
                throw new ArgumentException("The seated start is hidden.");
            var facing = seat.Facing?.Object;
            var forward = space.Forward(seat, facing == null ? null : FindObject(facing)?.Node);
            var result = new StudioBindings(owner.Id);
            foreach (var item in _room.Objects)
            {
                if (!string.IsNullOrEmpty(item.Node) && !space.Visible(item.Node)) continue;
                var work = FindAffordance(item, "work") ?? FindAffordance(item, "use");
                if (work != null && !(work.Sets?.Count > 0) && AffordanceAnchorKey(item, work) == key)
                    result.Work.Add(item.Id, work.Verb);
                if (FindAffordance(item, "look_out") != null || FindAffordance(item, "look") != null)
                    result.Attention.Add(item.Id);

                var drink = FindAffordance(item, "drink");
                if (drink == null || AffordanceAnchorKey(item, drink) != key || drink.Sets?.Count != 1 ||
                    !drink.Sets.TryGetValue("fill", out var fill) || fill != "empty" ||
                    item.States == null || !item.States.TryGetValue("fill", out var allowed) ||
                    !allowed.Contains("half") || !allowed.Contains("empty") ||
                    StudioFill(item.Id) == null || string.IsNullOrEmpty(item.Node) || seat.Pos == null) continue;
                var grip = space.Point(item.Node, new Vector3(0f, .08f, 0f));
                result.Drinks.Add(item.Id, new StudioReach(grip, seat.Pos, forward, rig));
            }
            return result;
        }

        private List<StudioTarget> DescribeTargets()
        {
            var result = new List<StudioTarget>();
            var bindings = _studio.Bindings;
            void Add(string id, string verb, string fill = null, string status = null)
            {
                result.Add(new StudioTarget { Id = id, Label = FindObject(id)?.Label, Verb = verb,
                    Fill = fill, Status = status, Reach = verb == "drink" ? bindings.Drinks[id].Describe() : null });
            }
            foreach (string id in bindings.Work.Keys) Add(id, "work");
            Add(bindings.Seat, "rest");
            foreach (string id in bindings.Attention) Add(id, "look");
            foreach (string id in bindings.Drinks.Keys) Add(id, "drink", StudioFill(id), DrinkStatus(id));
            return result;
        }
    }
}
