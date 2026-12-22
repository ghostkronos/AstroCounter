# AstroCounter

**Language / Dil:** **English** | [Türkçe](README.tr.md)

[![Build & Test](https://github.com/ghostkronos/AstroCounter/actions/workflows/build-test.yml/badge.svg)](https://github.com/ghostkronos/AstroCounter/actions)
[![License: AGPL-3.0](https://img.shields.io/badge/License-AGPL--3.0-blue.svg)](LICENSE)

A free Windows app for your photos of the night sky. It combines frames you took one after the other, counts the stars, finds out which part of the sky a photo shows, and collects everything on your own sky map. You do not need to know astronomy to start.

**[Download the latest version](https://github.com/ghostkronos/AstroCounter/releases/latest)**, [Installation](#installation), [First steps](#first-steps), [Common questions](#common-questions), [Building from source](#building-from-source)

![Start page](assets/screenshots/v2/en_01_start.png)

*The sky photos in these screenshots are drawn from a real star catalogue.*

## What you can do

**Combine frames.** Give it many frames of the same sky; it lines them up by their stars, removes satellite trails and reduces noise. It recognises dark frames among them and evens out dark corners and city light. Frames that came out far too dark are brightened first.

**Keep your photos together.** Every photo you add stays in My photos and your work is saved by itself: places and counts are there at the next start and are only worked out again when you ask. Under a combined photo you can see which frames it was made from. Your original files are never changed or deleted.

![My photos](assets/screenshots/v2/en_02_photos.png)

**Everything about a photo on one screen.** Adjust its light, lighten dark corners, smooth the noise as much as you like, and hold the mouse on the picture to compare it with the original. Find its place and click a galaxy, nebula or star to read what it is. Count its stars and save it to a new file.

![Photo page](assets/screenshots/v2/en_05_photo.png)

**Build your own sky map.** Photos whose place is found sit in the right spot on the map. The bending of wide-angle and fisheye lenses is taken into account. A star that several photos show is counted once. When the app is not sure, it does not show a wrong place.

![Flat map](assets/screenshots/v2/en_03_map.png)

**Look from inside the sky dome.** The same map can surround you as a turning sky. If you have [Stellarium](https://stellarium.org/), the two can move together, held the same way up.

![Sky dome](assets/screenshots/v2/en_04_dome.png)

**Share your sky.** Save the whole map as one `.astromap` file. Whoever opens it in AstroCounter can look around in your sky, with its photos and counts, without changing their own map. The file holds copies of the photos in it, but no folder names and no camera data such as the place where a photo was taken. You can also save the map as PNG, TIFF or JPG, and the star list as CSV or JSON.

**Fill your logbook.** It shows how many stars, constellations and Messier objects you have gathered, and has 26 achievements to go for.

![Logbook](assets/screenshots/v2/en_06_logbook.png)

**Never lost.** Each page introduces itself on your first visit. You can skip that, switch it off for good, or open it again with **Show me around**. And while the app is working, keep an eye on the sky: shooting stars can be caught.

## Installation

You need Windows 10 or 11 (64-bit). On the [Releases](https://github.com/ghostkronos/AstroCounter/releases/latest) page there are two packages; take the one you like better:

- **With setup:** `AstroCounter-Setup-win-x64.exe`. Installs the app for your user account and puts it in the Start menu. No administrator rights are needed.
- **Without setup:** `AstroCounter-portable-win-x64.zip`. Unpack it into a folder and run `AstroCounter.UI.exe`.

Nothing else has to be installed. The packages are not signed, so Windows may warn you at the first start: choose **More info**, then **Run anyway**.

**Updates:** After it starts, the app looks on GitHub for a new version, fetches it in the background and installs it when you close the app. Your photos, map, counts and settings stay, because they are kept in a folder of their own (`%LOCALAPPDATA%\AstroCounter`). Nothing about you is sent. You can switch this off on the Help page. Versions up to 1.4.1 cannot do this yet, so download the next one by hand once.

**Files that open:** DNG, FITS, TIFF, PNG, JPG, BMP. CR2, NEF and ARW do not open yet; convert them to DNG first.

**Computer:** The installed app takes about 550 MB. A graphics card with DirectX 12 and at least 2 GB of its own memory makes combining faster; without one the app uses the processor. The internet is only used for updates; your photos do not leave your computer.

**Removing it:** Remove the version with setup in the list of apps in Windows Settings; for the one without setup, delete its folder. Your library stays in `%LOCALAPPDATA%\AstroCounter`; delete that too if you do not want it any more. Your original photo files are not in there.

## First steps

1. **Add a photo.** Drop a file or a folder on the window. If you took many frames of the same sky, make one photo of them first with **Combine frames**. The result goes on the map when you say so.
2. **Open the photo.** Click it in My photos. The strip at the bottom has its steps, from combining and light to its place, its objects, the count and sharing; start with any of them.
3. **See it on your sky.** Add the photo to the map once its place is found. Switch between the flat map and the dome at the top, and click a star or an object to read about it.

**For better results:** Use a tripod and the self-timer. Focus on a bright star by hand. Take many short frames instead of one long one. Save DNG if you can; faint stars get lost in a JPG.

The **Help** page of the app (F1) has the first steps, tips for taking photos, help with common problems, a list of words and the keyboard shortcuts.

## Using it with Stellarium

On the My sky page, open Layers in the side panel and press **Connect to Stellarium**. The app switches on Stellarium's Remote Control plugin, keeps a copy of the old settings and starts Stellarium.

How to do it by hand, what to do when it does not connect, and what exactly is changed: [AstroCounter and Stellarium](docs/stellarium.md).

## Common questions

**The place of a photo was not found.** The usual reasons are too few stars, clouds, blur, or trees and buildings filling most of the photo. Combining several frames of the same sky often helps.

**Far too many or too few stars.** Change the sensitivity in the Count part of the photo, and leave out areas with trees, lamps or a date stamp.

**The photo is listed but its file is not found.** The file was moved or renamed. Press **Find file** and show where it is now.

**I removed something by mistake.** Undo it with Ctrl+Z.

**I saw an error.** [Open an issue](https://github.com/ghostkronos/AstroCounter/issues/new) and write what you were doing. Errors are noted in `%LOCALAPPDATA%\AstroCounter\errors.log`. It can contain folder names, so look through it before you attach it.

## How it works

| Task | Method |
|---|---|
| Counting stars | Light measuring (at several scales, for soft stars too) and a YOLO11n model trained on SDSS DR16 images, run on the graphics card with DirectML |
| Share of false counts | The same search is run on the negative of the photo; whatever turns up there is noise |
| Finding the place | Triangles of bright stars are compared with the catalogue, and candidate places are proven with fainter stars |
| Lens bending | Models of straight and fisheye lenses, radial correction and a thin-plate spline |
| Combining | On a graphics card with DirectX 12 and at least 2 GB of its own memory; otherwise on all processor cores. The result is the same |

**Catalogues:** 587,083 Gaia DR3 / Tycho-2 stars down to magnitude 10.5, a deep catalogue of 36.3 million stars down to magnitude 15, 117,955 Hipparcos stars, 13,963 OpenNGC objects and all 88 constellations. Because of the file size limit the deep catalogue is kept in parts in `catalogs/deep` and joined by the build (254 MB).

## Building from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/ghostkronos/AstroCounter.git
cd AstroCounter
dotnet test src/AstroCounter.slnx -c Release
dotnet run --project src/AstroCounter.UI/AstroCounter.UI.csproj -c Release
```

To make a portable version:

```powershell
dotnet publish src/AstroCounter.UI/AstroCounter.UI.csproj -c Release -r win-x64 --self-contained true -o release/AstroCounter-portable-win-x64
```

To train the AI model again on SDSS DR16 images:

```powershell
pip install ultralytics onnx onnxruntime requests pillow numpy
python scripts/download_real_astro_dataset.py
python scripts/train.py
```

| Folder | What is in it |
|---|---|
| `src/AstroCounter.Core` | The calculations: counting, finding places, combining, map, library, saving |
| `src/AstroCounter.UI` | The interface (WPF) |
| `src/AstroCounter.Tests` | Tests |
| `models`, `scripts` | The AI model and its training script |

## License

Copyright (c) 2026 AstroCounter Contributors. The program is free software under the [GNU Affero General Public License, version 3](LICENSE): you may use, change and pass it on, also changed, as long as you keep it under the same licence and make its source code available. It comes without any warranty. The source code of versions up to v1.4.1 was published under the MIT License.

The star catalogues are not covered by it: they are **ESA/Gaia/DPAC** data, distributed under [CC BY-NC 3.0 IGO](https://creativecommons.org/licenses/by-nc/3.0/igo/), and may not be used commercially. Source and credit text: [catalogs/README.md](src/AstroCounter.Core/catalogs/README.md).

The object catalogue (OpenNGC), the constellation lines and the YOLO model have terms of their own as well: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). AstroCounter is not affiliated with or endorsed by the Stellarium project.
