"""Downloads the stars of Gaia DR3 between two magnitudes from ESA's public archive, slice by slice.

Slices already on disk are skipped, so it can be stopped and started again. Positions are moved to the year 2026
with each star's own motion. Build the program's file from the folder with build_deep_catalog.py.

    python tools/download_gaia.py <folder> [from-magnitude=10.0] [to-magnitude=15.0]
"""
import io
import os
import sys
import time
import urllib.parse
import urllib.request
from concurrent.futures import ThreadPoolExecutor

import numpy as np

URL = "https://gea.esac.esa.int/tap-server/tap/sync"
ROW = np.dtype([("id", "<i8"), ("ra", "<f8"), ("dec", "<f8"), ("mag", "<f4"), ("bprp", "<f4")])
YEARS = 10.0  # Gaia DR3 gives positions for 2016.0


def slices(lo, hi):
    """Thinner slices where stars are more numerous: the server answers each within about a minute."""
    at = round(lo * 100)
    while at < round(hi * 100):
        step = 20 if at < 1100 else 10 if at < 1200 else 5 if at < 1300 else 2 if at < 1400 else 1
        end = min(at + step, round(hi * 100))
        yield at / 100, end / 100
        at = end


def fetch(folder, lo, hi):
    path = os.path.join(folder, f"g{lo:.2f}_{hi:.2f}.npy")
    if os.path.exists(path):
        return 0
    query = (
        "SELECT source_id, ROUND(ra,6) AS ra, ROUND(dec,6) AS dec, ROUND(pmra,1) AS pmra, ROUND(pmdec,1) AS pmdec, "
        "ROUND(phot_g_mean_mag,3) AS g, ROUND(bp_rp,2) AS c FROM gaiadr3.gaia_source "
        f"WHERE phot_g_mean_mag >= {lo:.2f} AND phot_g_mean_mag < {hi:.2f}")
    count = f"SELECT COUNT(*) AS n FROM gaiadr3.gaia_source WHERE phot_g_mean_mag >= {lo:.2f} AND phot_g_mean_mag < {hi:.2f}"
    for attempt in range(12):
        try:
            expected = int(ask(count).split()[1])
            t = np.genfromtxt(io.BytesIO(ask(query)), delimiter=",", skip_header=1, filling_values=np.nan,
                              dtype=[("id", "i8"), ("ra", "f8"), ("dec", "f8"), ("pmra", "f4"), ("pmdec", "f4"), ("g", "f4"), ("c", "f4")])
            if len(t) != expected:
                raise IOError(f"{len(t)} rows instead of {expected}")
            rows = np.empty(len(t), ROW)
            shift = YEARS / 3.6e6
            rows["id"], rows["mag"], rows["bprp"] = t["id"], t["g"], t["c"]
            rows["dec"] = np.clip(t["dec"] + np.nan_to_num(t["pmdec"]) * shift, -90, 90)
            rows["ra"] = (t["ra"] + np.nan_to_num(t["pmra"]) * shift / np.maximum(np.cos(np.radians(t["dec"])), 1e-4)) % 360
            with open(path + ".part", "wb") as f:
                np.save(f, rows)
            os.replace(path + ".part", path)
            return len(rows)
        except Exception as e:  # the archive is often overloaded: wait and ask again
            print(f"{lo:.2f}-{hi:.2f} try {attempt + 1}: {str(e)[:120]}", flush=True)
            time.sleep(min(120, 5 * 2 ** attempt))
    return None


def ask(query):
    data = urllib.parse.urlencode({"REQUEST": "doQuery", "LANG": "ADQL", "FORMAT": "csv", "MAXREC": 3000000, "QUERY": query}).encode()
    with urllib.request.urlopen(URL, data, timeout=600) as r:
        return r.read()


def main(folder, lo=10.0, hi=15.0):
    os.makedirs(folder, exist_ok=True)
    todo = list(slices(float(lo), float(hi)))
    start, done, stars = time.time(), 0, 0
    with ThreadPoolExecutor(4) as pool:
        for got in pool.map(lambda s: fetch(folder, *s), todo):
            done += 1
            stars += got or 0
            print(f"{done}/{len(todo)} {stars:,} stars, {time.time() - start:.0f} s{' FAILED' if got is None else ''}", flush=True)


if __name__ == "__main__":
    main(*sys.argv[1:])
