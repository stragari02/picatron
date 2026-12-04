<p align="center"><img src="docs/logo/picatron-256.png" width="128" alt="Picatron logo" /></p>

# Picatron

Desktop image viewer and organizer inspired by Picasa, built with **.NET 8** and **Avalonia UI**.
Designed for Windows; the core also works on macOS and Linux.

![Gallery](docs/gallery.png)

## What it does

### Library
- **Indexes the computer's drives** (or only the folders you choose) in the background, skipping system,
  program and development folders (`Windows`, `AppData`, `node_modules`, `bin`, `.git`…; the list is editable in Settings).
- **Instant startup**: the index is saved to disk and only the differences are checked on launch.
- **Watches folders**: anything copied, renamed or deleted from outside shows up on its own.
- **Drive tree** with only the folders that contain images, and their counts.
- **Formats**: JPG, PNG, GIF, BMP, WebP and ICO; on Windows also **HEIC/HEIF, AVIF, TIFF, camera RAW**
  (DNG, CR2, CR3, NEF, ARW…) and **videos** (MP4, MOV, MKV, AVI…), using the system thumbnails
  (they depend on the installed codecs, e.g. «HEIF Image Extensions» from the Microsoft Store).

### Gallery
- **Virtualized** Pinterest-style mosaic: shows tens of thousands of images with stable memory.
- Four sizes, **sorting** by date, name (natural order), size or folder, and a monthly **timeline**.
- **Search** by name, folder or tag, and **filters** by date, file size and shape.
- **Catalogs**: recent, screenshots, favorites, by rating, by tag, by year, by format and **albums**.
- **Ratings** (0–5 ★), **favorites** and **tags**, which follow the image when it's renamed or moved.
- EXIF orientation respected: phone photos display upright.

### Actions (on one or many images)
- **Lossless** rotation (JPEG: only the orientation tag changes), resized copies, batch rename,
  move, copy/paste, **drag** to a tree folder or to other apps, export to a folder or ZIP,
  print, **clean metadata** (GPS, camera, dates) and send to the recycle bin.
- **Undo** (Ctrl+Z) for rotate, rename, move, copies, edits, albums and metadata cleaning.
- **Duplicates**: a perceptual fingerprint groups identical or nearly identical copies and suggests which ones are extra.
- Non-destructive **editor**: crop with aspect ratios, brightness, contrast, saturation and auto adjust;
  saves a new copy.
- **View on map** (OpenStreetMap) for photos with a GPS location.

### Viewer
- Wheel zoom and drag to pan, double click 1×/2×, full screen, **slideshow**,
  a photo details panel (camera, exposure, GPS…) and side-by-side **comparison** of two images.

![Viewer](docs/viewer.png)

### File analysis
- **Header** (real format from its signature, fields and block structure) and **metadata** (EXIF, PNG texts, XMP…).
- **Dev mode**: odd metadata findings, **hidden messages** in the low bits (LSB) and in JPEG DCT
  coefficients (JSteg test), **embedded content** (executables, ZIP, RAR, PDF, scripts, data after the end),
  **entropy** map, file **strings**, SHA-256 and an HTML and JSON report.

## Keyboard shortcuts

| Key | Action |
|---|---|
| Click · Ctrl+click · Shift+click | Select · add/remove · range |
| Arrows · Home/End | Move through the gallery (Shift extends the selection) |
| Enter · double click | Open in the viewer |
| Ctrl+A · Esc | Select all · clear selection / close |
| Ctrl+F | Search |
| Ctrl+Z | Undo |
| Ctrl+C · Ctrl+V | Copy files · paste into the chosen folder |
| Del · F2 | Send to recycle bin · rename |
| 0–5 · F | Rating · favorite |
| Viewer: ← → · Space · I · F11 · 0 | Previous/next · slideshow · details · full screen · reset zoom |

## Where it stores its data

| File | Contents |
|---|---|
| `%APPDATA%\Picatron\settings.json` | Settings and window state |
| `%APPDATA%\Picatron\albums.json` | Albums |
| `%APPDATA%\Picatron\library.json` | Ratings, favorites and tags |
| `%LOCALAPPDATA%\Picatron\index.bin` | Image index (can be deleted: it's rebuilt) |
| `%LOCALAPPDATA%\Picatron\undo\` | Undo backups (emptied at startup) |

## Requirements and usage

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

```bash
dotnet run --project src/Picatron
```

It renders with the CPU by default (less memory); Settings lets you switch to the GPU (smoother).

## Tests

No external dependencies: a console executable that generates test images (with hidden messages,
embedded files, suspicious metadata…) and checks the analysis, lossless rotation, metadata cleaning,
duplicates and natural sorting.

```bash
dotnet run --project tests/Picatron.Tests
```

## Publishing

```powershell
./scripts/publish.ps1                                   # Windows x64
./scripts/publish.ps1 -Runtimes win-x64,linux-x64,osx-arm64 -Version 1.0.0
```

Builds self-contained executables (no .NET install needed) and one ZIP per system in `artifacts/`.

`build/publish-portable.ps1` builds the lighter portable ZIP for Windows x64 (requires the .NET 8 desktop runtime)
in `dist/`.

## Structure

```
src/Picatron/
  Controls/VirtualGallery.cs        Virtualized mosaic with group headers
  Controls/EntropyChart.cs          Entropy chart for the analysis
  Services/ImageScanner.cs          Drive walking and formats
  Services/IndexCache.cs            On-disk index
  Services/LibraryWatcher.cs        Folder watching
  Services/ThumbnailLoader.cs       Decoding with EXIF orientation
  Services/ShellThumbnails.cs       Windows thumbnails (HEIC, RAW, video…)
  Services/FileOperations.cs        Recycle bin, rotation, resized copies
  Services/JpegOrientation.cs       Lossless JPEG rotation
  Services/MetadataTools.cs         Keep or clean metadata without touching pixels
  Services/DuplicateFinder.cs       Perceptual fingerprint (dHash)
  Services/ImageEditor.cs           Crop and color adjustments
  Services/Analysis/                Format, EXIF, LSB, DCT and embedded content analyzers
  ViewModels/MainWindowViewModel.*  Window logic, split by area
  Views/MainWindow.axaml            User interface
tests/Picatron.Tests/               Tests
scripts/publish.ps1                 Publishing
build/publish-portable.ps1          Portable ZIP for Windows
```

## Known limitations

- HEIC, RAW and video thumbnails depend on Windows codecs; on macOS and Linux those formats aren't shown.
- The DCT analysis only supports sequential (non-progressive) JPEG and doesn't detect histogram-preserving methods (OutGuess).
- The interface is in English only.
- No auto-update or installer; `publish.ps1` builds portable executables.
