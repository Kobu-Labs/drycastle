"""A ground patch on a parcel wins over the parcel's yard: its type decides colour, detail and clutter there (ADR 0022)."""

import json

import numpy as np
import pytest
import yaml
from shapely.geometry import Point, box, shape

from drycastle_pipeline.core.rules import load_section
from drycastle_pipeline.detail import rust as R
from drycastle_pipeline.detail.build import build_village_detail
from drycastle_pipeline.export.scene import ParcelColours
from drycastle_pipeline.ground.areas import (
    ground_types,
    ground_units,
    patched_units,
    type_colours,
    with_patch_ground,
)
from drycastle_pipeline.props.props import run_props
from tests.synthetic import SYNTHETIC_ORIGIN, make_workspace

OX, OY = SYNTHETIC_ORIGIN
GREEN = "#1f7d0c"
PITCH = box(100, 50, 130, 80)  # inside the garden P-0002 (box(95, 40, 140, 100))
PAINT = {"paint_1f7d0c": {"attributes": {"colours": [GREEN]}}}


def ring(g):
    x0, y0, x1, y1 = g.bounds
    return [[OX + x0, OY + y0], [OX + x1, OY + y0], [OX + x1, OY + y1], [OX + x0, OY + y1]]


def write_edits(path, **patches):
    path.write_text(json.dumps({"version": 1, "ground_types": PAINT, "ground_patches": {
        pid: {"type": t, "polygon": ring(g)} for pid, (t, g) in patches.items()}}))
    return path


@pytest.fixture(scope="module")
def ws(tmp_path_factory):
    tmp = tmp_path_factory.mktemp("patch-ground")
    work = make_workspace(tmp)["work"]
    rules = tmp / "rules.yaml"
    rules.write_text(yaml.safe_dump({"spawns": {"count": 12}}))
    run_props(work, rules)
    return work, tmp


GARDEN = {"P-0002", "P-0002~GP-0001"}  # the garden and its patch piece (`only` names units)


def inside(res, geom):
    """The clutter instances and the patch triangles (by centroid) of a result that lie in ``geom``."""
    clutter = [c for rows in res.clutter.values() for kind, rs in rows.items() for c in rs if geom.contains(Point(c[0], c[1]))]
    p = res.patches
    cx, cy = p[:, [0, 3, 6]].mean(axis=1), p[:, [1, 4, 7]].mean(axis=1)
    tris = int(sum(geom.contains(Point(x, y)) for x, y in zip(cx, cy, strict=True)))
    return len(clutter), tris


def test_a_garden_yard_has_detail_all_over_when_nothing_is_drawn(ws) -> None:
    work, tmp = ws
    base = build_village_detail(work, edits_path=tmp / "none.json", only=GARDEN)
    assert all(n > 10 for n in inside(base, PITCH))  # the test below proves something


def test_a_colour_only_patch_on_a_garden_has_no_clutter_and_no_detail_patches(ws) -> None:
    work, tmp = ws
    edits = write_edits(tmp / "colour.json", **{"GP-0001": ("paint_1f7d0c", PITCH)})
    res = build_village_detail(work, edits_path=edits, only=GARDEN)
    assert inside(res, PITCH) == (0, 0)
    # the rest of the garden is still the yard
    rest = box(95, 40, 140, 100).difference(PITCH)
    clutter, tris = inside(res, rest)
    assert clutter > 100 and tris > 10
    # and no meadow raster
    assert res.stats["meadow_cells"] == 0


def test_a_patch_of_a_type_with_a_recipe_gets_the_detail_of_that_recipe(ws) -> None:
    work, tmp = ws
    edits = write_edits(tmp / "meadow.json", **{"GP-0001": ("meadow", PITCH)})
    res = build_village_detail(work, edits_path=edits, only=GARDEN)
    garden = build_village_detail(work, edits_path=tmp / "none.json", only=GARDEN)
    assert res.stats["meadow_cells"] > 0 and garden.stats["meadow_cells"] == 0  # the meadow raster covers the patch
    kinds = lambda r: {k for rows in r.clutter.values() for k in rows}
    assert kinds(res) != kinds(garden)
    assert "field" in res.stats["patch_triangles_by_type"] and "field" not in garden.stats["patch_triangles_by_type"]


def test_a_parcel_no_patch_touches_has_the_same_detail(ws) -> None:
    work, tmp = ws
    edits = write_edits(tmp / "colour.json", **{"GP-0001": ("paint_1f7d0c", PITCH)})
    for pid in ("P-0001", "P-0003", "P-0004", "P-0005"):
        a = build_village_detail(work, edits_path=tmp / "none.json", only={pid})
        b = build_village_detail(work, edits_path=edits, only={pid})
        assert a.clutter == b.clutter and a.patches.tobytes() == b.patches.tobytes(), pid
        assert a.stats["meadow_cells"] == b.stats["meadow_cells"]


def test_the_units_are_cut_where_a_patch_lies_and_nowhere_else(ws) -> None:
    work, _ = ws
    doc = json.loads((work / "parcels.json").read_text())
    types = {**ground_types(), **PAINT}
    units = ground_units(doc)
    patches = {"GP-0001": {"type": "paint_1f7d0c", "polygon": ring(PITCH)}}
    got = with_patch_ground(units, patches, doc["origin_epsg5514"], types)
    assert [u["id"] for u in got] == [u["id"] for u in units] + ["P-0002~GP-0001"]  # the pieces follow, the rest keeps its place
    assert all(g is u for g, u in zip(got, units, strict=False) if u["id"] != "P-0002")  # same dicts
    rest = shape(next(u for u in got if u["id"] == "P-0002")["polygon"])
    piece = next(u for u in got if u["id"] == "P-0002~GP-0001")
    assert rest.area == pytest.approx(box(95, 40, 140, 100).area - PITCH.area, abs=0.1)
    assert shape(piece["polygon"]).area == pytest.approx(PITCH.area, abs=0.1) and piece["ground_type"] == "paint_1f7d0c"
    assert with_patch_ground(units, {}, doc["origin_epsg5514"], types) is units
    # the higher ID wins an overlap; a water patch and a sliver cut nothing
    two = {**patches, "GP-0002": {"type": "meadow", "polygon": ring(box(120, 60, 135, 90))}}
    top = {u["id"]: shape(u["polygon"]) for u in with_patch_ground(units, two, doc["origin_epsg5514"], types)}
    assert top["P-0002~GP-0002"].area == pytest.approx(15 * 30, abs=0.1)
    assert top["P-0002~GP-0001"].area == pytest.approx(PITCH.area - box(120, 60, 130, 80).area, abs=0.1)
    water = {"GP-0003": {"type": "water", "polygon": ring(box(100, 50, 110, 60)), "water_y": 100.0}}
    assert with_patch_ground(units, water, doc["origin_epsg5514"], ground_types()) == units


def test_the_engine_gets_the_cut_units_and_the_terrain_takes_the_patch_colour(ws) -> None:
    work, tmp = ws
    edits = write_edits(tmp / "both.json", **{"GP-0001": ("paint_1f7d0c", PITCH), "GP-0002": ("meadow", box(100, 82, 130, 95))})
    from drycastle_pipeline.core.rules import DEFAULT_RULES

    doc, *_ = R.build_input(work, DEFAULT_RULES, edits)
    by_id = {u["id"]: u for u in doc["units"]}
    assert by_id["P-0002"]["recipe"] == "garden"
    assert by_id["P-0002~GP-0001"]["recipe"] == "" and by_id["P-0002~GP-0002"]["recipe"] == "field"
    assert by_id["P-0002~GP-0001"]["colour"] == [0x1F, 0x7D, 0x0C]
    assert [u["seq"] for u in doc["units"] if "~" not in u["id"]] == sorted(u["seq"] for u in doc["units"] if "~" not in u["id"])
    # the terrain: the colour of the patch inside the garden, the garden's own outside
    pj = json.loads((work / "parcels.json").read_text())
    types = ground_types(edits_path=edits)
    colours = ParcelColours(patched_units(pj, edits, types), {**load_section("terrain")["colours"], **type_colours(types)})
    pts = np.array([[115.0, 65.0], [97.0, 45.0]])
    assert colours(pts)[0].tolist() == [0x1F, 0x7D, 0x0C] and colours(pts)[1].tolist() != [0x1F, 0x7D, 0x0C]
