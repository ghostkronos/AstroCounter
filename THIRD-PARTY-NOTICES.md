# Data, models and names of others

The [MIT License](LICENSE) covers the program code of AstroCounter. What is listed here has its own terms.

| What | Where | Source | Licence |
|---|---|---|---|
| Star catalogues | `catalogs/` | ESA/Gaia/DPAC, Hipparcos | [CC BY-NC 3.0 IGO](https://creativecommons.org/licenses/by-nc/3.0/igo/), **not for commercial use**; see [catalogs/README.md](src/AstroCounter.Core/catalogs/README.md) |
| Galaxies, nebulae and clusters | built into the program | [OpenNGC](https://github.com/mattiaverga/OpenNGC) by Mattia Verga | [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) |
| Constellation lines | built into the program | match the "modern" sky culture of [Stellarium](https://github.com/Stellarium/stellarium-skycultures) in number and are credited to it | [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) |
| Star detection model | `models/astro_yolo11n.onnx` | trained for this project with [Ultralytics YOLO11](https://github.com/ultralytics/ultralytics) | Ultralytics states that models made with its software are under [AGPL-3.0](https://www.ultralytics.com/license) unless an enterprise licence is bought |

Changes: the catalogues were converted to a compact form and only the values the app needs were kept. Data under CC BY-SA stays under CC BY-SA in that form.

**Stellarium** is a separate program under the GNU GPL, version 2 or later. AstroCounter neither contains nor distributes it, and talks to it only through its Remote Control interface. Stellarium is a trademark of its owner; AstroCounter is not affiliated with or endorsed by the Stellarium project. More: [docs/stellarium.md](docs/stellarium.md).
