# Studio behavior experiment (v1)

Decision: isolate an opt-in, headless desk scenario. Keep the v1 room, package, plan and snapshot formats intact. A studio session owns one World, one actor at desk_chair/seat and a fixed scene. No renderer, external model, extra service or third-party package is required. World time comes only from IClock. Use the composition under samples/projects/studio_01, not the legacy room-only fixture.

## Goal and attention

- Start work on desk_pc (60 seconds) or rest in the chair (30 seconds) from idle. The goal retains its identity and the time actually spent on it. The primary activity is a real World segment. Only one can run.
- A three-second look at window_01 overlays either activity. Borrow the gaze, keep the progress clock running, then restore the prior target. A second action while the gaze is reserved returns busy. An overlay ends no later than its parent goal unless the goal is paused.
- Example: work starts at 0, look at 5, work and look coexist at 6, the gaze returns at 8, work completes once at 60. Ignoring the distraction has the same work progress. None of this changes ordinary World.Plan queuing and replacement.
- Cancelling a named action never abandons its goal. Abandoning a goal is explicit and unavailable while a hand action or look is in progress. Continue and defer do not consume body resources.

## Seated interaction

- Only a half-full cup on its original support at a reachable pose can be drunk. Compute the grip using the scene hierarchy and a seated two-link rig. Validate declared affordances and sample geometry before acting. The actor may be occupied, the target empty, unreachable, missing, unsupported or out of contact. Observation and submission use the same checks.
- The right hand, gaze and cup are reserved together. Goal progress pauses until the hand is free. The solver checks grip at 600 ms (10 mm tolerance) and rim contact at 1800 ms (15 mm tolerance). Only the second successful check consumes the water. Return at 3200 ms, finish at 4000 ms. The original support remains reserved throughout this fixed-scene experiment.
- Resolve due transitions in order before an input at the same time. Cancel with the cup in hand or fail at the rim and spend 800 ms putting it back. Otherwise release immediately. Preserve an already committed effect even if the final outcome is cancelled. An effect identifier binds consumption to its action. No frame callbacks can write effects.
- No activity is advanced twice by observing or by replaying a request. Time reversal cannot rewind an action. One large time jump must agree with small ticks. Callbacks are dispatched after the world lock is released.

## Client boundary

Each request names the current session, next sequential request number, observed revision, goal (if present) and one typed choice. Replays of the same accepted request return the same receipt. Different choices under the same number conflict. A spent number outside the replay window never becomes fresh. Reject stale observations without changing the goal. Clients must re-evaluate after a conflict. Model output cannot set time, state, identifiers or effects. Never invoke a model to complete a contact checkpoint.

The experimental Host uses an isolated store and opt-in routes. Disable legacy writers in a studio session and never import its checkpoint into a normal room. Snapshot recovery must retain committed water changes, release reserved resources at the original desk and resume the remaining goal without replaying downtime. An offline renderer makes no difference to this contract.
