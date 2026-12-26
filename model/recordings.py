"""Load the mod's recorded fights (.jsonl.gz files) and reject broken ones.

A fight file is an episode_meta line, the step lines (observation + the action taken, notes/DATA_PIPELINE.md §3),
then an episode_summary line. A partial or broken file must never become training data, so read_episode checks
it is complete and consistent and raises ValueError otherwise.
"""
from __future__ import annotations

import gzip
import json
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Iterator

from encoder import has_bad_value

# The 9 moves the policy chooses between. The index is the action ID the mod sends and receives.
ACTION_LABELS = (
    "Idle", "Left", "Right", "Jump", "Left + Jump", "Right + Jump",
    "Drop", "Left + Drop", "Right + Drop",
)
# Action ID -> the same action facing the other way: Left <-> Right, Left + Jump <-> Right + Jump, ...
MIRROR_ACTION = (0, 2, 1, 3, 5, 4, 6, 8, 7)

# A fight is rejected when more steps than this are off the decision cadence, or have NaN or infinite values:
# 5 steps, or 2% of its steps if more.
MAX_TIMING_SLIPS = 5
MAX_TIMING_SLIP_SHARE = 0.02


@dataclass
class Episode:
    """One recorded fight: one .jsonl.gz file with an episode_meta line, the step lines (observation + the action
    taken, notes/DATA_PIPELINE.md §3), then an episode_summary line."""
    path: Path
    metadata: dict[str, Any]
    steps: list[dict[str, Any]]
    summary: dict[str, Any]
    bad_value_steps: int = 0      # steps dropped for NaN or infinite values
    part: slice = field(default_factory=lambda: slice(None))  # the steps to use, when training splits a fight in two (split_fights)


def read_recordings(root: Path) -> Iterator[Episode]:
    """Every good fight under root, one at a time. Prints why a broken file is skipped."""
    for path in sorted(root.rglob("*.jsonl.gz")) if root.exists() else []:
        try:
            fight = read_episode(path)
        except Exception as error:
            print(f"SKIP {path}: {error}")
        else:
            yield fight


def read_episode(path: Path) -> Episode:
    """Read one fight file and check it is complete and consistent. Raises ValueError otherwise,
    because a partial or broken file must never become training data."""
    with gzip.open(path, "rt", encoding="utf-8") as stream:
        rows = [json.loads(line) for line in stream if line.strip()]
    meta, steps, summary = split_rows(rows)
    check_metadata(meta, steps, summary)

    # How many bad steps a fight may have before it is rejected.
    limit = max(MAX_TIMING_SLIPS, len(steps) * MAX_TIMING_SLIP_SHARE)
    check_steps(steps, meta.get("decision_cadence_ticks"), limit)
    check_ending(steps[-1], summary)

    # The encoder would quietly read NaN and infinity as 0 or "field missing", so drop those steps;
    # reject a fight full of them.
    clean = [step for step in steps if not has_bad_value(step["observation"])]
    bad = len(steps) - len(clean)
    if bad > limit or len(clean) < 2:
        raise ValueError(f"{bad} steps have NaN or infinite values")
    return Episode(path, meta, clean, summary, bad)


def split_rows(rows: list[dict[str, Any]]) -> tuple[dict, list[dict], dict]:
    """A fight file's lines -> (metadata, steps, summary), checking each line is where it should be."""
    if len(rows) < 3 or rows[0].get("record_type") != "episode_meta" or rows[-1].get("record_type") != "episode_summary":
        raise ValueError("expected episode_meta, one or more steps, and episode_summary")
    if any(row.get("record_type") != "step" for row in rows[1:-1]):
        raise ValueError("unexpected record type between metadata and summary")
    return rows[0], rows[1:-1], rows[-1]


def check_metadata(meta: dict[str, Any], steps: list[dict[str, Any]], summary: dict[str, Any]) -> None:
    """The file format is the one this code reads, and the fight says which boss it was and how long it ran."""
    if meta.get("schema_version") != "v1.0":
        raise ValueError(f"unsupported schema_version: {meta.get('schema_version')!r}")
    if not isinstance(meta.get("boss"), str) or not isinstance(meta.get("episode_id"), str):
        raise ValueError("metadata is missing boss or episode_id")
    if summary.get("total_steps") != len(steps):
        raise ValueError("summary total_steps does not match the number of step rows")


def check_steps(steps: list[dict[str, Any]], cadence: Any, limit: float) -> None:
    """Every step has a valid action, an observation and a tick later than the step before, and only the last step
    ends the fight. A few gaps off the decision cadence are fine (the recorder keeps going after a lag spike): each
    step is still a real (state, action) pair. Only a fight with more than `limit` slips is rejected, since its
    timing can't be trusted."""
    previous_tick, slips = None, 0
    for index, step in enumerate(steps, 1):
        action = step.get("action_executed")
        if type(action) is not int or not 0 <= action < len(ACTION_LABELS):
            raise ValueError(f"step {index} has an invalid action_executed")
        if not isinstance(step.get("observation"), dict):
            raise ValueError(f"step {index} has no observation object")
        if type(step.get("tick")) is not int:
            raise ValueError(f"step {index} has no integer tick")
        if previous_tick is not None:
            if step["tick"] <= previous_tick:
                raise ValueError(f"step ticks are not increasing at step {index}")
            slips += type(cadence) is int and step["tick"] - previous_tick != cadence
        if index < len(steps) and (step.get("terminated") or step.get("truncated")):
            raise ValueError(f"step {index} ends before the episode summary")
        previous_tick = step["tick"]
    if slips > limit:
        raise ValueError(f"{slips} steps don't follow decision_cadence_ticks={cadence}; timing is unreliable")


def check_ending(final_step: dict[str, Any], summary: dict[str, Any]) -> None:
    """A win or a death terminates the fight; anything else (a timeout, leaving the arena) truncates it."""
    should_terminate = summary.get("outcome") in ("victory", "player_death")
    if bool(final_step.get("terminated")) != should_terminate or bool(final_step.get("truncated")) == should_terminate:
        raise ValueError("final step termination flags do not match the episode outcome")
