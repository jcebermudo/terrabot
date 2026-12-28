"""Small functions and field lists that more than one file can use. Nothing here depends on the other helpers.

What is here
    SKIPPED_FIELDS    recorded fields the model does not read
    has_bad_value     NaN or infinity in a field the model reads (recordings and AI play both check this)
    is_number         a JSON number or boolean
"""
from __future__ import annotations

from typing import Any

import numpy as np

BAD_NUMBERS = {"NaN", "Infinity", "-Infinity"}  # how the mod writes NaN and infinity (EpisodeFile.cs)

# Recorded only for checking recordings. notes/DATA_PIPELINE.md says they are not model inputs.
DEBUG_FIELDS = {"abs_x", "abs_y", "raw_buff_ids", "raw_buff_times", "raw_ai", "entity_id", "name"}
# Fight clocks. With few fights they let the policy memorize "at second 43, go left" instead of reacting
# to the boss, and the day/night countdown is the same clock shifted.
CLOCK_FIELDS = {"time_since_fight_started", "time_to_day_night_transition"}
SKIPPED_FIELDS = DEBUG_FIELDS | CLOCK_FIELDS


def has_bad_value(value: Any) -> bool:
    """True if a NaN or infinite number appears in a field the model reads (as the mod's strings or as floats).
    SKIPPED_FIELDS are ignored: a NaN there must not block a step the model can use."""
    if isinstance(value, dict):
        return any(has_bad_value(item) for key, item in value.items() if key not in SKIPPED_FIELDS)
    if isinstance(value, list):
        return any(has_bad_value(item) for item in value)
    if isinstance(value, float):
        return not np.isfinite(value)
    return isinstance(value, str) and value in BAD_NUMBERS


def is_number(value: Any) -> bool:
    """True for JSON numbers and booleans (booleans become 0.0 / 1.0)."""
    return isinstance(value, (int, float))
