"""Supported consolidated release trains and their inventory baselines."""
from __future__ import annotations

import json
from pathlib import Path
import re

TRAINS_FILE = Path(__file__).with_name("release-trains.json")
TRAINS = json.loads(TRAINS_FILE.read_text(encoding="utf-8"))
VERSION = re.compile(r"(?P<train>[0-9]+\.[0-9]+)\.(?:0|[1-9][0-9]*)(?P<preview>-preview\.[1-9][0-9]*)?\Z")


def candidate_version_pattern(*, include_previews: bool = True) -> re.Pattern[str]:
    """Match canonical versions, optionally including previews on trains that allow them."""
    alternatives = []
    for train, rules in TRAINS.items():
        pattern = re.escape(train) + r"\.(?:0|[1-9][0-9]*)"
        if include_previews and rules["allow_preview"] is True:
            pattern += r"(?:-preview\.[1-9][0-9]*)?"
        alternatives.append(pattern)
    return re.compile(r"(?:" + "|".join(alternatives) + r")\Z")


def train_rules(version: str) -> dict | None:
    """Return the release-train rules for a supported candidate version, or None."""
    match = VERSION.fullmatch(version)
    rules = TRAINS.get(match["train"]) if match is not None else None
    if rules is None or (match["preview"] is not None and rules["allow_preview"] is not True):
        return None
    return rules


def inventory_baseline_name(version: str) -> str:
    """Return the reviewed inventory baseline for a supported candidate version."""
    rules = train_rules(version)
    if rules is None:
        raise ValueError(f"Unsupported consolidated candidate version: {version!r}")
    return rules["inventory_baseline"]


def id_set_name(version: str) -> str | None:
    """Return the reviewed package ID list for a supported candidate version, or None."""
    rules = train_rules(version)
    return None if rules is None else rules["id_set"]
