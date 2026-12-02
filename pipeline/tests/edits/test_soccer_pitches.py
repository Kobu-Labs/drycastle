"""Soccer pitches: the edits section and the soccer_pitch.json builder."""

import numpy as np

from drycastle_pipeline.edits.schema import dump_text, parse, validate
from drycastle_pipeline.export.docs import build_soccer_pitches


class SlopeTerrain:
    def surface(self, x, y) -> np.ndarray:
        return 190.0 + 0.5 * np.asarray(x, dtype=float)


def _doc(entry: dict) -> dict:
    return {"version": 1, "parcels": {}, "soccer_pitches": {"SP-0001": entry}}


def test_soccer_pitches_validate_roundtrip_and_omit_when_empty() -> None:
    ok = {"version": 1, "parcels": {}, "soccer_pitches": {
        "SP-0001": {"position": [-588819, -1249483.5]},
        "SP-0002": {"position": [-589000, -1249600], "yaw_deg": 12.5, "length": 60, "width": 36, "goal_width": 5, "goal_height": 2}}}
    assert validate(ok) == []
    assert parse(ok).soccer_pitches == ok["soccer_pitches"] and '"soccer_pitches"' in dump_text(parse(ok))
    assert '"soccer_pitches"' not in dump_text(parse({"version": 1, "parcels": {}}))
    assert validate(_doc({"position": [1, 2], "width": 4, "goal_width": 4})) == []


def test_soccer_pitch_rejects_bad_entries() -> None:
    for bad in ({}, {"position": [1]}, {"position": [1, 2], "yaw_deg": "east"}, {"position": [1, 2], "length": 0},
                {"position": [1, 2], "width": -3}, {"position": [1, 2], "goal_height": 0}, {"position": [1, 2], "goal_width": True},
                {"position": [1, 2], "width": 30, "goal_width": 31}, {"position": [1, 2], "goal_width": 40},  # 40 > the default width 36
                {"position": [1, 2], "kind": 1}):
        assert validate(_doc(bad)), bad
    assert validate({"version": 1, "parcels": {}, "soccer_pitches": {"P-1": {"position": [1, 2]}}})


def test_build_soccer_pitches_is_local_with_defaults_and_terrain_z() -> None:
    pitches = {"SP-0002": {"position": [110.5, 220], "yaw_deg": 90, "length": 50, "width": 30, "goal_width": 4, "goal_height": 2.4},
               "SP-0001": {"position": [104, 205]}}
    doc = build_soccer_pitches(pitches, [100.0, 200.0], SlopeTerrain())
    assert doc is not None and doc["version"] == 1 and "z up" in doc["axes"]
    assert doc["pitches"] == [
        {"id": "SP-0001", "x": 4.0, "y": 5.0, "z": 192.0, "yaw_deg": 0.0, "length": 60.0, "width": 36.0, "goal_width": 5.0, "goal_height": 2.0},
        {"id": "SP-0002", "x": 10.5, "y": 20.0, "z": 195.25, "yaw_deg": 90.0, "length": 50.0, "width": 30.0, "goal_width": 4.0, "goal_height": 2.4}]
    assert build_soccer_pitches({}, [0.0, 0.0], SlopeTerrain()) is None
    assert build_soccer_pitches(pitches, [100.0, 200.0], None) is None  # the centre needs the terrain height
