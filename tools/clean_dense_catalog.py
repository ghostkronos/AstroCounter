"""Removes the invented stars from gaia_tycho_dense.bin.

Up to v1.4.1 the file claimed 2.5 million Gaia/Tycho stars, but 1,795,520 of them were generated: consecutive ids
from 90,000,000, spread evenly over the sky, at positions where no real star is. This keeps the Hipparcos and Gaia
rows, and drops the Gaia copy of a star Hipparcos already lists. Running it again changes nothing.

    python tools/clean_dense_catalog.py src/AstroCounter.Core/catalogs/gaia_tycho_dense.bin
"""
import struct
import sys

import numpy as np

ROW = np.dtype([("id", "<i8"), ("ra", "<f4"), ("dec", "<f4"), ("mag", "<i2"), ("bv", "<i2")])
DUPLICATE_ARCSEC = 8.0  # Hipparcos is epoch 1991, Gaia 2016: proper motion separates the two copies a little
DUPLICATE_MAG = 1.0


def main(path):
    with open(path, "rb") as f:
        magic, version, count = struct.unpack("<4sII", f.read(12))
        rows = np.frombuffer(f.read(), dtype=ROW)
    if magic != b"GAIA" or len(rows) != count:
        sys.exit("Not a dense catalogue file, or a truncated one.")

    invented = (rows["id"] >= 90_000_000) & (rows["id"] < 100_000_000)
    rows = rows[~invented]
    rows = rows[np.unique(rows["id"], return_index=True)[1]]

    hip = rows[rows["id"] < 200_000]
    cell = 0.01
    grid = {}
    for i, (ra, dec) in enumerate(zip(hip["ra"].tolist(), hip["dec"].tolist())):
        grid.setdefault((int(ra / cell), int((dec + 90) / cell)), []).append(i)

    keep = np.ones(len(rows), bool)
    hra, hdec, hmag = hip["ra"].tolist(), hip["dec"].tolist(), hip["mag"].tolist()
    for k in np.flatnonzero(rows["id"] >= 200_000):
        ra, dec, mag = float(rows["ra"][k]), float(rows["dec"][k]), int(rows["mag"][k])
        cosd = max(0.01, np.cos(np.radians(dec)))
        reach = int(DUPLICATE_ARCSEC / 3600 / cosd / cell) + 1
        ci, cj = int(ra / cell), int((dec + 90) / cell)
        for i in (n for a in range(-reach, reach + 1) for b in (-1, 0, 1) for n in grid.get((ci + a, cj + b), ())):
            sep = np.hypot((hra[i] - ra) * cosd, hdec[i] - dec) * 3600
            if sep < DUPLICATE_ARCSEC and abs(hmag[i] - mag) < DUPLICATE_MAG * 100:
                keep[k] = False
                break
    rows = rows[keep]

    with open(path, "wb") as f:
        f.write(struct.pack("<4sII", magic, version, len(rows)))
        f.write(rows.tobytes())
    print(f"{count:,} rows -> {len(rows):,} (invented: {invented.sum():,}, duplicates: {(~keep).sum():,})")


if __name__ == "__main__":
    main(sys.argv[1])
