# Agent Wake Contract (v0.2 target, normative specification)

Status: **Implemented (2026-11-08)**. The scheduler is in `src/AIRoom.Host/AgentWakeScheduler.cs`; process startup and standard input reuse `CommandProcess`. Contract tests are in `tests/AIRoom.Tests/WakeTests.cs` (H-WAKE-01~06). The v0.1 `samples/scripts/wake-loop.example.sh` remains a minimal polling example and does not satisfy the merging, rate limiting, and backoff described here.
The agent is an external process; the Host only wakes it and provides facts. This document does not specify which model the agent uses or how it writes prompts.

## 1. Configuration

| Argument | Default | Meaning |
| --- | --- | --- |
| `--wake-cmd <cmd>` | None | Wake command; not configuring it disables waking |
| `--wake-interval-min <n>` | 12 | Heartbeat interval (minutes), minimum 1 |
| `--wake-timeout-s <n>` | 60 | Per-wake timeout (seconds), minimum 5 |
| `--wake-max-per-hour <n>` | 60 | Wakes per hour limit; 0 means unlimited |
| `--wake-min-gap-s <n>` | 10 | Minimum gap between two wakes (seconds) |

The command comes only from local configuration; events and context are passed only through standard input and **must not be spliced into the command line** (R-SEC-7). The command runs as the current user without privilege elevation.

## 2. Triggers

| Trigger | Condition |
| --- | --- |
| `events` | Unread events exist (activity finished, observer arrives/leaves, daypart change, etc.) |
| `observer` | The observer's presence state changed |
| `heartbeat` | The current heartbeat interval has elapsed since the last wake |

Multiple triggers within a 5-second window are merged into one; triggers arriving while a wake is running are deferred to the next one. At most one wake process runs at any time.

## 3. Wake Payload

Standard input receives UTF-8 JSON:

```json
{
  "wake": "events",
  "at": "2026-11-06T21:30",
  "events": [
    { "event": "activity_finished", "at": "2026-11-06T21:27", "digest": "…" }
  ],
  "truncated": false
}
```

- `wake`: `events` / `observer` / `heartbeat`; when multiple reasons coexist, `events` takes priority, then `observer`.
- `events`: events since the last **successful** wake, in occurrence order; an empty array if there are none.
- `truncated`: true if events were dropped due to buffer overflow.
- **Does not include** tokens, full world state, or audio/path information. The agent reads the token from the local token file.

## 4. Agent Obligations

1. After being woken, first `POST /observe` to fetch current facts, then decide whether to `POST /plan`.
2. The wake payload must not be treated as authoritative state; events may be merged, truncated, or duplicated.
3. Do not run long loops: handle one decision per wake and exit. When waiting is needed, the next wake drives it.
4. Exit code 0 means handled; non-zero, crash, or timeout is all recorded as failure.

## 5. Rate Limiting and Backoff

- Minimum gap: at least `--wake-min-gap-s` between two wakes; even a higher-priority trigger cannot breach this gap and can only be merged into the next wake.
- Hourly cap: once reached, no more heartbeat wakes, but `events`/`observer` triggers are retained for the next hourly window.
- Idle cost reduction: after 3 consecutive heartbeats with no new events and no accepted plan, the heartbeat interval doubles, up to 60 minutes; the default interval is restored immediately upon an event, an observer change, or an accepted plan.
- Failure backoff: the 1st through 5th consecutive failures wait 10 seconds, 30 seconds, 2 minutes, 5 minutes, and 15 minutes respectively; from the 6th failure onward, wait 30 minutes before probing again. New events arriving during the failure are retained in the buffer.
- Failures do not affect world advancement, ticks, persistence, or other event outlets.

## 6. Event Buffer

- Default capacity is 200 entries; on overflow, the oldest events are dropped and `truncated=true` is set.
- After a successful wake, delivered events are cleared; on failure they are retained and delivered together next time (duplicates are possible, and the agent must tolerate them).
- When `--webhook`/`--webhook-cmd` is configured, the event outlet and the wake buffer are independent; failure of one outlet must not block the other.

## 7. Security and Privacy

- Listen only on loopback; remote addresses cannot trigger wakes.
- Command output is written to the Host log at debug level, not to the standard output protocol; tokens must not be logged.
- If the wake command itself accesses the network, that is user-configured behavior; the documentation must warn that data leaves the local machine.

## 8. Observability

The Host log records: trigger reason, merged count, whether `truncated`, exit code, duration, and backoff state. Logs do not record event bodies or agent input/output.

## 9. Rule Numbering

| ID | Rule |
| --- | --- |
| R-WAKE-1 | Three trigger types (events, observer change, heartbeat); 5-second window merging; at most one wake process at any time |
| R-WAKE-2 | The payload contains only `wake`/`at`/`events`/`truncated`, with no token or full world state; delivery is best-effort |
| R-WAKE-3 | The agent must `POST /observe` before deciding whether to `POST /plan`, and must not treat the payload as authoritative state |
| R-WAKE-4 | Minimum gap 10 seconds, at most 60 per hour; even higher-priority triggers can only be merged and cannot breach the gap |
| R-WAKE-5 | After 3 consecutive idle heartbeats, the interval doubles up to 60 minutes; an event, observer change, or accepted plan immediately restores the default |
| R-WAKE-6 | Failure backoff 10 seconds / 30 seconds / 2 minutes / 5 minutes / 15 minutes; after 5 consecutive failures, pause 30 minutes before probing again |
| R-WAKE-7 | The event buffer is bounded (default 200); overflow drops the oldest and sets `truncated=true`; events are retained on failure and cleared on success |
| R-WAKE-8 | Commands come only from local configuration, events are passed only via standard input, never spliced into the command line, no privilege elevation, and no blocking of ticks |

## 10. Tests

- `H-WAKE-01`: multiple events within 5 seconds start the command only once.
- `H-WAKE-02`: the event JSON received by the command matches the order of occurrence and contains no token.
- `H-WAKE-03`: timeout/non-zero exit triggers backoff, and the world keeps advancing.
- `H-WAKE-04`: the hourly cap and minimum gap take effect.
- `H-WAKE-05`: after 3 consecutive idle heartbeats the interval doubles, and it recovers when an event occurs.
- `H-WAKE-06`: event buffer overflow sets `truncated=true` and drops the oldest events.
