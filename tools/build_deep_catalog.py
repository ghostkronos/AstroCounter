"""Packs the slices fetched by download_gaia.py into catalogs/gaia_deep.bin, the faint part of the star catalogue.

The file is also written in parts to catalogs/deep, small enough for GitHub; those are what belongs into git. The
build puts them together again.

Stars that gaia_tycho_dense.bin already holds are left out, so the program can use both files side by side.

    python tools/build_deep_catalog.py <folder> src/AstroCounter.Core/catalogs

Layout, little endian: "GDEP", version, number of stars, faintest magnitude x 1000 (uint32 each); then for every cell
of the sky the index of its first star, plus the total (uint32); then 7 bytes a star, brightest first within a cell:
position inside the cell in right ascension and in declination (uint16, 65536 = whole cell), magnitude x 1000 (uint16)
and colour (BP-RP + 1) x 25 (uint8, 255 = unknown). Cells are one degree of declination high and about one degree
wide: band b, from the south pole, has max(1, round(360 cos(b - 89.5 degrees))) of them.
"""
import glob
import os
import re
import struct
import sys

import numpy as np

BASE = np.dtype([("id", "<i8"), ("ra", "<f4"), ("dec", "<f4"), ("mag", "<i2"), ("bv", "<i2")])
STAR = np.dtype([("x", "<u2"), ("y", "<u2"), ("mag", "<u2"), ("colour", "u1")])
SAME_ARCSEC, SAME_MAG = 8.0, 1.0
PART = 45_000_000


def main(folder, catalogs):
    files = sorted(glob.glob(os.path.join(folder, "g*.npy")), key=lambda p: float(re.search(r"g([\d.]+)_", os.path.basename(p))[1]))
    edges = [tuple(map(float, re.search(r"g([\d.]+)_([\d.]+)\.npy", os.path.basename(p)).groups())) for p in files]
    for (_, end), (start, _) in zip(edges, edges[1:]):
        if abs(end - start) > 1e-6:
            sys.exit(f"A slice is missing between magnitude {end} and {start}: run download_gaia.py again.")

    stars = np.concatenate([np.load(p) for p in files])
    with open(os.path.join(catalogs, "gaia_tycho_dense.bin"), "rb") as f:
        f.read(12)
        base = np.frombuffer(f.read(), BASE)
    total = len(stars)
    stars = stars[~np.isin(stars["id"], base["id"])]

    # The bright file lists some stars under their Hipparcos number only.
    hip = base[base["id"] < 200_000]
    bright = np.flatnonzero(stars["mag"] < 14)
    bright = bright[np.argsort(stars["dec"][bright])]
    dec, ra, mag = (stars[k][bright].astype(float) for k in ("dec", "ra", "mag"))
    reach = SAME_ARCSEC / 3600
    low, high = np.searchsorted(dec, hip["dec"] - reach), np.searchsorted(dec, hip["dec"] + reach)
    hits = []
    for h, i, j in zip(hip, low, high):
        east = (ra[i:j] - h["ra"] + 180) % 360 - 180
        apart = np.hypot(east * np.cos(np.radians(h["dec"])), dec[i:j] - h["dec"])
        hits.append(i + np.flatnonzero((apart < reach) & (np.abs(mag[i:j] - h["mag"] / 100.0) < SAME_MAG)))
    same = np.unique(bright[np.concatenate(hits)]) if hits else np.empty(0, int)
    stars = np.delete(stars, same)

    band = np.clip(np.floor(stars["dec"] + 90), 0, 179).astype(int)
    width = np.maximum(1, np.round(360 * np.cos(np.radians(np.arange(180) - 89.5)))).astype(int)
    first = np.concatenate([[0], np.cumsum(width)])
    across = stars["ra"] % 360 * width[band] / 360
    column = np.minimum(across.astype(int), width[band] - 1)
    cell = first[band] + column
    order = np.lexsort((stars["mag"], cell))
    start = np.searchsorted(cell[order], np.arange(first[-1] + 1))

    out = np.empty(len(stars), STAR)
    out["x"] = np.clip((across - column) * 65536, 0, 65535)
    out["y"] = np.clip((stars["dec"] + 90 - band) * 65536, 0, 65535)
    out["mag"] = np.round(stars["mag"] * 1000)
    colour = np.clip(np.round((stars["bprp"] + 1) * 25), 0, 254)
    out["colour"] = np.where(np.isnan(colour), 255, np.nan_to_num(colour))
    path = os.path.join(catalogs, "gaia_deep.bin")
    with open(path, "wb") as f:
        f.write(struct.pack("<4sIII", b"GDEP", 1, len(out), round(edges[-1][1] * 1000)))
        f.write(start.astype("<u4").tobytes())
        f.write(out[order].tobytes())
    parts = os.path.join(catalogs, "deep")
    os.makedirs(parts, exist_ok=True)
    for old in glob.glob(os.path.join(parts, "gaia_deep.bin.*")):
        os.remove(old)
    with open(path, "rb") as f:
        for number, piece in enumerate(iter(lambda: f.read(PART), b""), 1):
            with open(os.path.join(parts, f"gaia_deep.bin.{number:02d}"), "wb") as part:
                part.write(piece)
    print(f"{total:,} stars read, {len(out):,} written ({len(same):,} known by Hipparcos number), "
          f"magnitude {edges[0][0]} to {edges[-1][1]}, {os.path.getsize(path) / 1e6:.0f} MB")


if __name__ == "__main__":
    main(*sys.argv[1:])
