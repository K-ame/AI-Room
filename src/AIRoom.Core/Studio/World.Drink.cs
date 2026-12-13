using System;
using System.Collections.Generic;

namespace AIRoom.Core
{
    public sealed partial class World
    {
        private string StudioFill(string id) =>
            id != null && _objectStates.TryGetValue(id, out var state) && state.TryGetValue("fill", out var fill)
                ? fill : null;

        private string DrinkStatus(string id)
        {
            if (id == null) return _studio.Bindings.Drinks.Count == 0 ? "unbound" : "multiple";
            if (_studio.Action != null || _studio.Holder != "desk") return "busy";
            if (StudioFill(id) == "empty") return "empty";
            if (StudioFill(id) != "half") return "unsupported_fill";
            if (!_studio.Bindings.Drinks[id].Reachable) return "unreachable";
            return _current == null ? "no_goal" : "available";
        }

        private void CancelOverlay(string reason, List<Action> notes)
        {
            if (_studio.Holder == "hand")
            {
                _studio.Motion.Recover(_cursor);
                _studio.Motion.Describe(_studio.Action);
                _studio.Action.Outcome = reason;
                BumpRevision();
            }
            else EndOverlay(reason, notes);
        }

        private void AdvanceOverlay(StudioAction action, List<Action> notes)
        {
            switch (_studio.Motion.Advance())
            {
                case StudioContact.Finished:
                    EndOverlay("completed", notes);
                    return;
                case StudioContact.Recovered:
                    _studio.Holder = "desk";
                    EndOverlay(action.Outcome, notes);
                    return;
                case StudioContact.MissedGrip:
                    EndOverlay("miss_grip", notes);
                    return;
                case StudioContact.Gripped:
                    if (_studio.Holder != "desk" || StudioFill(action.Target) != "half")
                    {
                        EndOverlay("miss_grip", notes);
                        return;
                    }
                    _studio.Holder = "hand";
                    break;
                case StudioContact.MissedRim:
                    CancelOverlay("miss_lip", notes);
                    return;
                case StudioContact.RimAtMouth:
                    if (_studio.Holder != "hand" || StudioFill(action.Target) != "half")
                    {
                        CancelOverlay("miss_lip", notes);
                        return;
                    }
                    // The only write to the cup in this session. No legacy 'use' is queued.
                    action.EffectId = action.Id + "/sip";
                    _objectStates[action.Target]["fill"] = "empty";
                    _log.Add(_cursor, "auto", _text.DrankWater);
                    NotifyObjectStateChanged(notes, action.Target, "fill", "empty");
                    break;
                case StudioContact.Released:
                    _studio.Holder = "desk";
                    break;
                default:
                    throw new InvalidOperationException("Invalid studio action phase.");
            }
            _studio.Motion.Describe(action);
            BumpRevision();
        }
    }
}
