#!/usr/bin/env bash
# EXAMPLE ONLY. Wakes your agent every N minutes with the life guide prompt.
# This is a minimal polling loop: it has no event coalescing, rate limiting or backoff.
# The Host's --wake-cmd already provides those rules (docs/spec/agent-wake.md); use this
# script only when you need a scheduler outside the Host.
#
# AGENT_CMD must be a command that runs ONE turn of your own agent non-interactively and
# reads the prompt from stdin. It comes from you (local configuration); nothing from the
# room is ever put into this command line.
#
#   AGENT_CMD='your-agent-cli --some-flags' ./samples/scripts/wake-loop.example.sh
#
# A system scheduler (cron, systemd timer, Windows Task Scheduler) works just as well.
set -u
INTERVAL_MIN="${INTERVAL_MIN:-12}"
PROMPT_FILE="${PROMPT_FILE:-samples/prompts/life_guide.en.md}"
: "${AGENT_CMD:?Set AGENT_CMD to a command that runs one agent turn and reads the prompt from stdin}"

while true; do
  sh -c "$AGENT_CMD" < "$PROMPT_FILE" || echo "agent call failed" >&2
  sleep $((INTERVAL_MIN * 60))
done
