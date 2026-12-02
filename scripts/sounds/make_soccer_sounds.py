#!/usr/bin/env python3
"""Synthesises PLACEHOLDER sounds of the Soccer event (#509) into assets/drycastle-generated-sounds/ (mono, CC0). There are no recordings yet: replace the files
(or put a real take first in sounds.json's "files") when there are.

  soccer_kick.ogg           0.16 s  a leather thud: a short falling sine (170 -> 55 Hz) with a click of noise
  soccer_whistle.ogg        0.55 s  a referee's pea whistle: 2.9 kHz with a 38 Hz flutter, short attack and release
  soccer_whistle_long.ogg   1.60 s  the full-time whistle: the same, longer, with a small swell
  soccer_cheer.ogg          3.00 s  a crowd: band-limited noise (400-3200 Hz) that swells, with a rippling level, then fades

Deterministic (fixed seed). Needs numpy and ffmpeg:

    python3 scripts/sounds/make_soccer_sounds.py [--out DIR]
"""
import argparse
import sys
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "lib"))
from audio import RATE, encode_ogg

ROOT = Path(__file__).resolve().parents[2]


def t_axis(seconds: float) -> np.ndarray:
    return np.arange(int(seconds * RATE)) / RATE


def band_noise(rng: np.random.Generator, n: int, lo: float, hi: float) -> np.ndarray:
    """White noise filtered to lo..hi Hz in the frequency domain."""
    spec = np.fft.rfft(rng.standard_normal(n))
    f = np.fft.rfftfreq(n, 1 / RATE)
    spec[(f < lo) | (f > hi)] = 0
    return np.fft.irfft(spec, n)


def kick() -> np.ndarray:
    rng = np.random.default_rng(1)
    t = t_axis(0.16)
    freq = 55 + 115 * np.exp(-t * 38)
    thud = np.sin(2 * np.pi * np.cumsum(freq) / RATE) * np.exp(-t * 26)
    click = band_noise(rng, len(t), 800, 5000) * np.exp(-t * 140) * 0.5
    return np.tanh((thud + click) * 1.6)


def whistle(seconds: float, swell: float) -> np.ndarray:
    t = t_axis(seconds)
    flutter = 1 + 0.35 * np.sin(2 * np.pi * 38 * t)
    freq = 2900 * (1 + swell * np.sin(np.pi * t / seconds)) + 40 * np.sin(2 * np.pi * 6 * t)
    w = np.sin(2 * np.pi * np.cumsum(freq) / RATE) * flutter + 0.25 * np.sin(2 * np.pi * np.cumsum(freq * 2) / RATE)
    env = np.minimum(1.0, t / 0.02) * np.clip((seconds - t) / 0.06, 0, 1)
    return w * env


def cheer() -> np.ndarray:
    rng = np.random.default_rng(2)
    seconds = 3.0
    t = t_axis(seconds)
    body = band_noise(rng, len(t), 400, 3200)
    ripple = 0.75 + 0.25 * band_noise(rng, len(t), 1, 9) / 2.5  # slow level changes, like many voices
    swell = np.minimum(1.0, t / 0.5) ** 1.5 * np.clip((seconds - t) / 1.2, 0, 1)
    return body * ripple * swell


def pcm16(mix: np.ndarray, peak_db: float) -> np.ndarray:
    return (mix * 10 ** (peak_db / 20) / np.max(np.abs(mix)) * 32767).astype("<i2")


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default=str(ROOT / "assets/drycastle-generated-sounds"))
    args = ap.parse_args()
    for name, wave, peak in [
        ("soccer_kick", kick(), -3),
        ("soccer_whistle", whistle(0.55, 0.0), -8),
        ("soccer_whistle_long", whistle(1.6, 0.04), -8),
        ("soccer_cheer", cheer(), -6),
    ]:
        out = Path(args.out) / f"{name}.ogg"
        pcm = pcm16(wave, peak)
        encode_ogg(pcm, out)
        print(f"wrote {out} ({len(pcm) / RATE:.2f} s)")


if __name__ == "__main__":
    main()
