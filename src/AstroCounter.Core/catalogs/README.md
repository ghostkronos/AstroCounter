# Star catalogues

| File | Contents |
|---|---|
| `gaia_tycho_dense.bin` | 587,083 stars of Gaia DR3 and Hipparcos, complete to about magnitude 10.5 |
| `deep/gaia_deep.bin.01` … `06` | 36,292,716 fainter stars of Gaia DR3, to magnitude 15; joined to `gaia_deep.bin` when building |

## Source and licence

Credit: **ESA/Gaia/DPAC**. Gaia data are distributed under the
[CC BY-NC 3.0 IGO](https://creativecommons.org/licenses/by-nc/3.0/igo/) licence
([ESA's licence page](https://www.cosmos.esa.int/web/gaia-users/license)): free to use and pass on with credit, **not
for commercial purposes**. The licence of this project (AGPL-3.0) covers the program, not these files.

> This work has made use of data from the European Space Agency (ESA) mission Gaia
> (https://www.cosmos.esa.int/gaia), processed by the Gaia Data Processing and Analysis Consortium (DPAC,
> https://www.cosmos.esa.int/web/gaia/dpac/consortium). Funding for the DPAC has been provided by national
> institutions, in particular the institutions participating in the Gaia Multilateral Agreement.

Data release: Gaia Collaboration, Vallenari et al. (2023), *Gaia Data Release 3*, A&A 674, A1. The brightest stars come
from ESA's Hipparcos mission (ESA, 1997, SP-1200).

Changes to the original: only position, magnitude (G) and colour (BP-RP) are kept, rounded; positions of the deep part
are moved to the year 2026 with each star's proper motion. The deep part was fetched from the
[Gaia archive](https://gea.esac.esa.int/archive/) with `tools/download_gaia.py` and packed with
`tools/build_deep_catalog.py`.
