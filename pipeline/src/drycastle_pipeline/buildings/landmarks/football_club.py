"""Hand-modelled football clubhouse of Drycastle (property G-0434, parcel P-1083): the changing rooms with the covered stand of the village pitch.

From the owner's photos (2026-12-02, ~/ihrisko.png from the pitch, a Street View capture of the back): a single storey;
the pitch side pink render with small barred windows high up, under a long green canopy on green posts with a fascia board
("FC SUCHOHRAD", the text is not drawn); in front of it a stand of four concrete tiers with wooden benches and a yellow
rail. The back grey render with five big windows behind white shutters. Low sheet roof.
Guessed (no camera fit: no corner of the pitch side is clear of the canopy and the fans): every height and size; the roof a
lean-to falling to the back; the windows of the pitch side placed from the photo's spacing; the west wall blank.
The fascia's lettering is block letters; the rail runs on along the pitch (west to the pitch's end, east 15 m past the stand) on the
ground heights sampled into GROUND.
Not modelled: the lamp masts, the AC unit, the fence, the neighbouring parts (w378920506, w378920543,
w378920409 keep their generated houses).

The stand and the canopy stand OUTSIDE the footprint, in front of the pitch side (edge c3 -> c4, facing the pitch).
Built with ``landmark_kit``; ``garage.py`` is the reference.
"""

import itertools
import math
import re

from drycastle_pipeline.buildings.landmarks.catalog import _Solids
from drycastle_pipeline.buildings.landmarks.kit import (
    Frame,
    boundary,
    check_footprint,
    edge,
    plinth,
    prism,
    sheet_roof,
    to_mesh,
    window,
)
from drycastle_pipeline.core.mesh import Mesh

MODEL = "football_club"
BUILDING = "w378920473"
C0, C1, C2, C3, C4, C5 = (
    (361.76, -30.934),
    (361.508, -27.933),
    (345.64, -29.683),
    (346.318, -43.192),
    (368.573, -41.307),
    (367.759, -30.298),
)
RING = (C0, C1, C2, C3, C4, C5)
RINGS = {BUILDING: RING}

HIGH, LOW = 4.4, 3.4  # wall top at the pitch side, at the back (lean-to falling to the back)
OVERHANG, END_OH = 0.3, 0.2
TIERS, RISE, TREAD, TOP_TREAD = (
    4,
    0.4,
    0.8,
    1.2,
)  # the stand: tiers from the front (lowest), the top one by the wall
FRONT_WALK = 1.0  # level ground between the lowest tier and the rail
STAND_S = (
    -2.0,
    26.0,
)  # along the pitch side from c3 (the wall is 22.3 m; it runs on past w378920543's front)
CANOPY_S = (-2.5, 26.5)
CANOPY_D, CANOPY_Z = 4.9, 4.45  # depth out from the wall; underside
FASCIA_Z = (4.4, 5.5)
POST_D, POST_EVERY = 4.6, 5.8
RAIL_H = 1.0
RAIL_D = (
    TOP_TREAD + (TIERS - 1) * TREAD + FRONT_WALK
)  # out from the wall, on the canopy's post line
RAIL_S = (
    -25.5,
    41.0,
)  # west: to the pitch's west end line (the village side); east: 15 m past the stand
RAIL_EVERY = 2.0
# the ground on the rail's line, metres from the building base, every 2 m of s from -26 (terrain of data/village/work, 2026-12-02;
# the building's pad is flat from -4 to 14)
GROUND_S0, GROUND_STEP = -26.0, 2.0
GROUND = (-0.81, -0.82, -0.8, -0.79, -0.78, -0.78, -0.76, -0.74, -0.72, -0.69, -0.34, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
          0.0, -0.26, -0.24, -0.22, -0.2, -0.19, -0.18, -0.18, -0.46, -0.75, -0.78, -0.81, -0.81, -0.82, -0.81)  # fmt: skip
SIGN = "FC.SUCHOHRAD"  # the fascia's lettering ("." the dot between)
SIGN_Z, SIGN_H, SIGN_PITCH = (
    4.6,
    0.72,
    1.9,
)  # bottom, height and letter pitch of the lettering; the dot takes half a pitch

PINK, GREY, PLINTH_C = [222, 184, 176], [170, 168, 160], [150, 146, 138]
CONCRETE, CONCRETE_EDGE, WOOD = [176, 172, 162], [150, 146, 138], [156, 118, 76]
GREEN, GREEN_DARK, YELLOW = [104, 158, 78], [62, 104, 58], [222, 192, 52]
FRAME_C, GLASS, BARS, SHUTTER = [214, 212, 206], [58, 66, 72], [70, 72, 74], [234, 234, 230]
ROOF_STYLE = {
    "sheets": ([128, 132, 134], [122, 126, 130], [134, 136, 138]), "worn": ([118, 108, 98],), "streaks": ([104, 96, 88],),
    "seam": [112, 116, 120], "underside": [120, 112, 100], "panel": 0.55,
    "worn_share": 0.08, "streak_share": 0.06, "worn_streak_share": 0.3, "seam_height": 0.04,
}  # fmt: skip
CANOPY_STYLE = {
    **ROOF_STYLE,
    "sheets": (GREEN_DARK, [58, 98, 56], [66, 108, 62]),
    "worn": ([90, 110, 80],),
    "underside": [210, 214, 206],
}

# (edge, s0, width, z0, height, kind): edge 3 is the pitch side (c3 -> c4), edge 1 the back (c1 -> c2); s from the left seen from outside
OPENINGS = (
    (3, 4.0, 0.7, 2.6, 0.75, "barred"),
    (3, 6.8, 0.7, 2.6, 0.75, "barred"),
    (3, 8.4, 1.3, 2.3, 1.05, "barred"),
    (3, 10.6, 0.7, 2.6, 0.75, "barred"),
    (3, 14.6, 0.7, 2.6, 0.75, "barred"),
    (3, 18.2, 0.7, 2.6, 0.75, "barred"),
    *((1, 1.4 + k * 2.9, 1.5, 1.0, 1.5, "shutter") for k in range(5)),
)

FRAME = Frame(C3, C2, C4)  # a: from the pitch side to the back; v: along the pitch side
WIDE = math.dist(C3, C4)
_BACK = max(FRAME.av(p)[0] for p in RING)


def _roof_z(a: float) -> float:
    return HIGH - (HIGH - LOW) * a / _BACK


def _top(p) -> float:
    return _roof_z(FRAME.av(p)[0]) + 0.05


def _house(S: _Solids, detail: bool) -> None:
    y = FRAME.at(
        FRAME.av(C0)[0], 0.0
    )  # on the west wall, level with the notch: splits the footprint in two convex parts
    for part in ((C3, C4, C5, C0, y), (y, C0, C1, C2)):
        prism(S, list(part), [-0.3] * len(part), [_top(p) for p in part], GREY)
    lo = boundary(FRAME, (C3, C4))
    hi_w, hi_e = boundary(FRAME, (C2, C1)), boundary(FRAME, (C0, C5))
    v_mid = FRAME.av(C0)[1]
    for v0, v1, hi, seed in ((-END_OH, v_mid, hi_w, ":w"), (v_mid, WIDE + END_OH, hi_e, ":e")):
        sheet_roof(
            S,
            FRAME,
            _roof_z,
            lambda v: lo(v) - OVERHANG,
            lambda v, h=hi: h(v) + OVERHANG,
            v0,
            v1,
            detail,
            seed=BUILDING + seed,
            collision=GREY,
            **ROOF_STYLE,
        )


def _stand(S: _Solids, detail: bool) -> None:
    s0, s1 = STAND_S
    d = 0.0
    for k in reversed(range(TIERS)):  # from the wall out
        depth = TOP_TREAD if k == TIERS - 1 else TREAD
        edge(S, C3, C4, s0, s1, d, d + depth, -0.3, RISE * (k + 1), CONCRETE)
        d += depth
    for k in range(
        int((CANOPY_S[1] - CANOPY_S[0]) // POST_EVERY) + 1
    ):  # canopy posts on the level walk
        s = CANOPY_S[0] + 0.3 + k * POST_EVERY
        edge(S, C3, C4, s, s + 0.14, POST_D, POST_D + 0.14, -0.3, CANOPY_Z, GREEN)
    c0, c1 = CANOPY_S
    edge(
        S, C3, C4, c0, c1, CANOPY_D - 0.06, CANOPY_D, FASCIA_Z[0], FASCIA_Z[1], GREEN
    )  # the fascia board
    if not detail:
        edge(S, C3, C4, c0, c1, 0.0, CANOPY_D, CANOPY_Z, CANOPY_Z + 0.15, GREEN_DARK)
        return
    cf = Frame(
        C3, (C3[0] + (C4[1] - C3[1]), C3[1] + (C3[0] - C4[0])), C4
    )  # a: out from the wall (towards the pitch), v: along it

    def cz(a: float) -> float:
        return CANOPY_Z + 0.3 * a / CANOPY_D  # rises to the fascia

    sheet_roof(
        S,
        cf,
        cz,
        lambda v: 0.0,
        lambda v: CANOPY_D - 0.06,
        c0,
        c1,
        True,
        seed=BUILDING + ":canopy",
        **CANOPY_STYLE,
    )
    edge(
        S,
        C3,
        C4,
        c0,
        c1,
        CANOPY_D,
        CANOPY_D + 0.02,
        FASCIA_Z[1] - 0.12,
        FASCIA_Z[1],
        [236, 236, 230],
    )  # white top edge
    edge(S, C3, C4, c0, c1, CANOPY_D, CANOPY_D + 0.02, FASCIA_Z[0], FASCIA_Z[0] + 0.1, GREEN_DARK)
    # tier noses and the wooden benches, one plank per tier (the top tier's bench at its front)
    d = 0.0
    for k in reversed(range(TIERS)):
        depth = TOP_TREAD if k == TIERS - 1 else TREAD
        z = RISE * (k + 1)
        edge(
            S,
            C3,
            C4,
            s0,
            s1,
            d + depth - 0.05,
            d + depth + 0.01,
            z - 0.06,
            z + 0.005,
            CONCRETE_EDGE,
        )
        b = d + depth - 0.45
        edge(S, C3, C4, s0 + 0.3, s1 - 0.3, b, b + 0.32, z + 0.4, z + 0.45, WOOD)
        for s in [s0 + 0.5 + j * 2.0 for j in range(int((s1 - s0 - 1.0) // 2.0) + 1)]:
            edge(S, C3, C4, s, s + 0.06, b + 0.12, b + 0.2, z, z + 0.4, CONCRETE_EDGE)
        d += depth


def _ground(s: float) -> float:
    """The ground under the rail at s, from the building base."""
    k = min(max((s - GROUND_S0) / GROUND_STEP, 0.0), len(GROUND) - 1.001)
    i = int(k)
    return GROUND[i] + (GROUND[i + 1] - GROUND[i]) * (k - i)


def _rail(S: _Solids) -> None:
    """The rail between the stand and the pitch, on the ground: green posts every RAIL_EVERY, two yellow tubes."""
    s0, s1 = RAIL_S
    n = math.ceil((s1 - s0) / RAIL_EVERY)
    posts = [s0 + (s1 - s0) * k / n for k in range(n + 1)]
    for s in posts:
        edge(
            S,
            C3,
            C4,
            s - 0.03,
            s + 0.03,
            RAIL_D,
            RAIL_D + 0.06,
            _ground(s) - 0.4,
            _ground(s) + RAIL_H + 0.03,
            GREEN,
        )
    for a, b in itertools.pairwise(posts):
        ga, gb = _ground(a), _ground(b)
        for z, t in ((RAIL_H, 0.06), (0.5, 0.045)):
            edge(
                S,
                C3,
                C4,
                a,
                b,
                RAIL_D + 0.005,
                RAIL_D + 0.055,
                (ga + z - t, gb + z - t),
                (ga + z, gb + z),
                YELLOW,
            )


# 5 x 7 block letters, top row first
GLYPHS = {
    "F": ("#####", "#....", "#....", "####.", "#....", "#....", "#...."),
    "C": (".####", "#....", "#....", "#....", "#....", "#....", ".####"),
    "S": (".####", "#....", "#....", ".###.", "....#", "....#", "####."),
    "U": ("#...#", "#...#", "#...#", "#...#", "#...#", "#...#", ".###."),
    "H": ("#...#", "#...#", "#...#", "#####", "#...#", "#...#", "#...#"),
    "O": (".###.", "#...#", "#...#", "#...#", "#...#", "#...#", ".###."),
    "R": ("####.", "#...#", "#...#", "####.", "#.#..", "#..#.", "#...#"),
    "A": (".###.", "#...#", "#...#", "#####", "#...#", "#...#", "#...#"),
    "D": ("####.", "#...#", "#...#", "#...#", "#...#", "#...#", "####."),
}


def _lettering(S: _Solids) -> None:
    """SIGN in yellow block letters on the fascia, centred on it: one box per run of a glyph row."""
    widths = [SIGN_PITCH / 2 if ch == "." else SIGN_PITCH for ch in SIGN]
    s = (CANOPY_S[0] + CANOPY_S[1] - sum(widths)) / 2
    px_h = SIGN_H / 7
    for ch, w in zip(SIGN, widths, strict=True):
        if ch == ".":  # a square dot at mid height
            side = 3 * px_h
            a = s + (w - side) / 2
            edge(
                S,
                C3,
                C4,
                a,
                a + side,
                CANOPY_D,
                CANOPY_D + 0.025,
                SIGN_Z + 2 * px_h,
                SIGN_Z + 5 * px_h,
                YELLOW,
            )
            s += w
            continue
        glyph = GLYPHS[ch]
        px_w = (w * 0.8) / len(glyph[0])  # the rest of the pitch is the gap
        for r, row in enumerate(glyph):
            z1 = SIGN_Z + SIGN_H - r * px_h
            for m in re.finditer("#+", row):
                a = s + m.start() * px_w
                edge(
                    S,
                    C3,
                    C4,
                    a,
                    a + (m.end() - m.start()) * px_w,
                    CANOPY_D,
                    CANOPY_D + 0.025,
                    z1 - px_h,
                    z1,
                    YELLOW,
                )
        s += w


def building_mesh(b: dict, detail: bool = True) -> Mesh:
    """The clubhouse with its stand, or the collision (``detail`` False: walls, tiers, posts, canopy slab; no trim)."""
    check_footprint(MODEL, b, RINGS)
    S = _Solids()
    _house(S, detail)
    _stand(S, detail)
    _rail(S)
    if not detail:
        return to_mesh(S)
    edge(
        S, C3, C4, -0.02, WIDE + 0.02, 0.0, 0.015, 0.0, HIGH - 0.02, PINK
    )  # the pitch side's pink render
    for i, s0, w, z0, h, kind in OPENINGS:
        p, q = RING[i], RING[(i + 1) % len(RING)]
        if kind == "barred":
            window(
                S,
                p,
                q,
                s0,
                s0 + w,
                z0,
                z0 + h,
                FRAME_C,
                GLASS,
                bars=BARS,
                bars_n=(4 if w > 1 else 2, 1),
            )
        else:
            window(S, p, q, s0, s0 + w, z0, z0 + h, FRAME_C, SHUTTER, casements=2)
    _lettering(S)
    for i in (1, 2):
        plinth(S, RING[i], RING[(i + 1) % len(RING)], PLINTH_C)
    return to_mesh(S)
