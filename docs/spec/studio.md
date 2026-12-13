# Studio behavior experiment (v1)

Decision: isolate an opt-in, headless desk scenario. Keep the v1 room, package, plan and snapshot formats intact. A studio session owns one World, one seated actor at the project start anchor and a fixed scene. No renderer, external model, extra service or third-party package is required. World time comes only from IClock. Use the composition under samples/projects/studio_01, not the legacy room-only fixture.

## Project bindings

The room author controls the available activities. Only the start seat with a matching sit affordance is required. A work or use affordance at that seat without an effect enables work. Each look_out or look affordance enables a gaze target. Drinking needs a seated drink affordance, a visible scene binding, a fill state and exactly one declared effect setting fill to empty. An absent role removes only that option. Resolve every candidate by object id, independent of declaration order or the names in the example below. A drink never updates a sibling object.

The observation lists targets, labels and per-prop availability. The legacy fill and drink_status fields describe a single cup. With several cups, read the individual targets. A checkpoint retains the exact goal target and all cup states. A single-cup v1 checkpoint can resume when there is only one matching target.

## Goal and attention

- Start work on desk_pc (60 seconds) or rest in the chair (30 seconds) from idle. The goal retains its identity and the time actually spent on it. The primary activity is a real World segment. Only one can run.
- A three-second look at window_01 overlays either activity. Borrow the gaze, keep the progress clock running, then restore the prior target. A second action while the gaze is reserved returns busy. An overlay ends no later than its parent goal unless the goal is paused.
- Example: work starts at 0, look at 5, work and look coexist at 6, the gaze returns at 8, work completes once at 60. Ignoring the distraction has the same work progress. None of this changes ordinary World.Plan queuing and replacement.
- Cancelling a named action never abandons its goal. Abandoning a goal is explicit and unavailable while a hand action or look is in progress. Continue and defer do not consume body resources.

## Seated interaction

The motion clock reserves gaze for a look. Drinking also reserves the right hand and support, which pauses the goal clock. Body sampling returns world-space shoulder, elbow, wrist and prop grip in metres. The motion emits contact events. Only World may transfer possession or commit a state change. A cancelled carry starts recovery at the current pose and retraces the traversed path.

The body uses the seat's yaw or faces the authored target object's scene origin on the horizontal plane. The fallback when neither is defined is -Z. Parent scale, Y then X then Z rotation, translation and ancestor visibility are resolved in the same order as in the editor. Hidden targets disappear from the activity list. A hidden start seat is invalid.

Each eligible drink target exposes `reach` in world metres. Compare `distance_m` with the safe interval from `min_reach_m` to `max_reach_m`. The entire reach, lift and sip path must also be feasible. When present, `suggested_world_delta` is a tested displacement at constant support height. Convert it to the parent frame before editing a child placement. It checks reach only. The author still needs to verify support and clearance.

- Only a half-full cup on its original support at a reachable pose can be drunk. Compute the grip using the scene hierarchy and a seated two-link rig. Validate declared affordances and sample geometry before acting. The actor may be occupied, the target empty, unreachable, missing, unsupported or out of contact. Observation and submission use the same checks.
- The right hand, gaze and cup are reserved together. Goal progress pauses until the hand is free. The solver checks grip at 600 ms (10 mm tolerance) and rim contact at 1800 ms (15 mm tolerance). Only the second successful check consumes the water. Return at 3200 ms, finish at 4000 ms. The original support remains reserved throughout this fixed-scene experiment.
- Resolve due transitions in order before an input at the same time. Cancel with the cup in hand or fail at the rim and spend 800 ms putting it back. Otherwise release immediately. Preserve an already committed effect even if the final outcome is cancelled. An effect identifier binds consumption to its action. No frame callbacks can write effects.
- No activity is advanced twice by observing or by replaying a request. Time reversal cannot rewind an action. One large time jump must agree with small ticks. Callbacks are dispatched after the world lock is released.

## Client boundary

Each request names the current session, next sequential request number, observed revision, goal (if present) and one typed choice. Replays of the same accepted request return the same receipt. Different choices under the same number conflict. A spent number outside the replay window never becomes fresh. Reject stale observations without changing the goal. Clients must re-evaluate after a conflict. Model output cannot set time, state, identifiers or effects. Never invoke a model to complete a contact checkpoint.

The experimental Host uses an isolated store and opt-in routes. Disable legacy writers in a studio session and never import its checkpoint into a normal room. Snapshot recovery must retain committed water changes, release reserved resources at the original desk and resume the remaining goal without replaying downtime. An offline renderer makes no difference to this contract.

## Transport and recovery

Start with `--room <room.airoom.json> --studio-scene <scene.airoom.json>`. In this experimental mode the only routes are health, shutdown, POST /studio/v1/observe and POST /studio/v1/decide. All existing transport checks apply. Ordinary rooms do not expose the studio routes. Do not combine this mode with the old state override, viewer, demo agent, wake command or external outlets.

Send an empty object to observe. Copy session_id, next_request_id (as request_id), revision (as if_revision), goal.id if present (as goal_id) and exactly one member of options (as choice) to decide. The server rejects unrecognized fields. The last 64 accepted receipts are replayable. Unknown or conflicting requests never replace active actions. A rejected choice is a 200 with accepted=false. A storage fault blocks further reads and writes with 503 until restart.

The reference Agent projects these facts into a list of numbered options. The model returns only `{"option":1}` or another valid one-based integer index. The client maps this back to the exact choice in the same observation. Never forward a model-supplied target, request identifier or effect. Invalid, ambiguous or stale decisions do not silently acquire a new revision.

For this bounded session, persist a complete checkpoint on each revision, on shutdown and at intervals of at most 30 simulated seconds while active. Keep a single serialized owner. Flush a temporary file in the same directory and atomically replace studio/checkpoint.json before exposing a transition. A checksum detects corruption and a binding hash prevents replay against a different room or scene. An incompatible or damaged file blocks startup. The durable boundary is the last successful replacement. An abrupt stop can lose elapsed time since the last checkpoint, never an acknowledged drink. Restart increments the revision and ends an unfinished action as recovered with its existing effect id, if any. --no-persist starts a fresh, in-memory session.
