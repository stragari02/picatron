<p align="center"><img src="docs/logo/picatron-256.png" width="112" alt="Picatron logo" /></p>

# Picatron

**A fast, offline photo and video organizer for Windows, built with .NET 8 and Avalonia.**
It indexes every drive on your machine, opens a browsable gallery in about two seconds, and includes a forensic analyzer that detects hidden data inside image files.

![Status](https://img.shields.io/badge/status-active%20development-blue)
![.NET](https://img.shields.io/badge/.NET-8.0-512BD4)
![Avalonia](https://img.shields.io/badge/Avalonia-11.3-8B44AC)
![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Linux-lightgrey)
![License](https://img.shields.io/badge/license-PolyForm%20Strict%201.0.0-orange)

**Download:** _[latest release — link placeholder](#)_ · **Demo video:** _[placeholder](#)_

---

## Visual Preview

![Gallery](docs/gallery.png)

![Viewer](docs/viewer.png)

_Screenshots use a synthetic sample library._

---

## The Problem & Why It Matters

Most people have tens of thousands of photos spread across drives, download folders, phone backups and old disks. Google discontinued Picasa years ago, and nothing local has really replaced it:

- **The Windows Photos app** only shows the folders you add to it, gets slow on large libraries, and has no real organizing tools.
- **Cloud services** require you to upload everything, which costs money and privacy, and they lose your folder structure.
- **Pro tools (Lightroom and similar)** are built around catalogs and imports. That is heavy if you just want to find, view and tidy up your files.

A naive viewer also breaks down at scale: it creates one UI element per image, decodes full-resolution files for thumbnails, and walks every drive on every launch. With 20,000+ images that means multi-GB memory use and a minute-long startup.

Picatron works on your files exactly where they live: no import step, no account, nothing leaves your machine.

---

## Key Features

**Finding and browsing**
- Indexes every drive (or only the folders you choose) and skips system, program and dev folders (`Windows`, `AppData`, `node_modules`…). Your **Pictures and Desktop** folders are loaded first and always visible in the tree. Every desktop gets a labeled shortcut at the top of the tree: **Desktop** is always the one Windows shows on screen (even when OneDrive moved it to `OneDrive\Desktop`), plus the old local one, other OneDrive desktops and the public one if it holds images, and OneDrive files that are only in the cloud are indexed too.
- **Plug and browse:** USB sticks, memory cards and portable disks connected while Picatron is open appear in the tree and are indexed on the spot; when unplugged they leave the gallery, and their ratings, tags and albums are kept for next time.
- **Instant reopen:** a binary index on disk lets the gallery show immediately; only the differences are checked in the background.
- **New folders** right from the folder tree (right-click a folder, or the button next to its title).
- **Drag folders in the tree** onto another folder to move them (hold **Ctrl** to copy); ratings, tags and albums follow the files, and **Ctrl+Z** undoes it. Folders dragged in from Explorer work too.
- **Compare two folders** (right-click a folder → Compare with another folder…): the gallery shows both, and the images and videos they share are highlighted in orange, by **same name**, **identical content** or **visually similar** image.
- **Stays in sync:** files copied, renamed or deleted by other programs show up without a manual refresh.
- Virtualized mosaic gallery that stays smooth with 20,000+ images, plus a monthly timeline, search, filters (media type, date, size, shape) and smart catalogs (recent, screenshots, by year, by format).
- **Find copies of one image** (right-click → Find copies of this image…): a split window shows the image and its details on the left and, on the right, a drive and folder browser to choose where to look; it lists files with the same name and images that look more than 90 % alike (resized, re-encoded or converted), with their similarity. The image itself is never listed, even when searching its own folder or reaching it by another path. Results can be selected (click, Ctrl, Shift) and the main selection bar floats over the window to rotate, rename, move, delete, rate them and more; the list follows the changes, and the gallery selection comes back on close.
- **Find this face in other photos** (right-click a photo, or the selection bar's More menu): the same window, in face mode. The faces in the photo are found and numbered (on the image and as small crops; a click leaves one out), and the search lists photos where any chosen face appears with 90 % or more similarity, with how many faces match. Everything runs offline. 90 % is the model's same-person threshold, so it finds the same people in other photos, not only copies; 100 % is the same face in the same photo.
- **Drag selection like Explorer:** press on an empty spot of the gallery (also in Find duplicates and in Find copies / face results) and drag; every card the rectangle touches is selected. **Ctrl** toggles, **Shift** adds, the view scrolls by itself past its edge, and a click on an empty spot unselects.
- Hovering a photo frosts its top half and shows the **album it belongs to** (or its folder).
- HEIC, AVIF, TIFF, camera RAW and video thumbnails through the Windows shell; built-in video playback with LibVLC.
- **English and Spanish** UI (Settings → Language), four color themes and an optional translucent selection bar.

**Organizing**
- Ratings, favorites, tags and albums. Your notes follow an image when it's renamed or moved.
- Batch actions: **lossless JPEG rotation**, resized copies, batch rename, move, drag and drop to other apps, export to a folder or ZIP.
- Deleting sends images to the recycle bin; hold **Ctrl** in the confirmation dialog to delete them permanently instead.
- **Recycle bin view** (Catalogs → Recycle bin): the images and videos in the Windows recycle bin, to restore them to their folder or delete them for good. If the original folder can't be used (a disconnected drive, a folder Windows won't let you write to), Picatron asks for another folder or drive; **Restore to another folder or drive…** does it directly.
- **Undo (Ctrl+Z)** for every file-changing action.
- **Duplicate finder** based on perceptual hashing: it finds resized or re-encoded copies too, not just byte-identical ones.
- Non-destructive editor (crop, brightness, contrast, saturation, auto-levels) that always saves a new file.

**Privacy and security**
- **Metadata cleaner:** removes GPS, camera and date data without re-encoding the pixels.
- **File analyzer (dev mode):** checks the real format from the file signature, flags tampered EXIF and finds data appended after the image end, embedded executables or archives, and LSB / JPEG-DCT steganography. Exports HTML and JSON reports with SHA-256 hashes.

---

## Architecture & System Design

Picatron is a **single-process desktop monolith** using **MVVM**. That's a deliberate choice: there is no server, no multi-user state and no deployment pipeline to justify more layers. What matters is a strict separation between **UI (Views)**, **UI state (ViewModels)** and **pure file and image logic (Services)**, so the heavy code can be tested and reused without a window.

```mermaid
flowchart LR
    subgraph UI["Views (Avalonia XAML)"]
        MW[MainWindow<br/>gallery · viewer · HUD]
        VG[VirtualGallery<br/>custom virtualizing panel]
        LV[LazyView<br/>dialogs · analysis window]
    end

    subgraph VM["ViewModels (CommunityToolkit.Mvvm)"]
        MWVM["MainWindowViewModel<br/>partial classes by area:<br/>Index · Filters · Selection · Actions<br/>Transfer · Undo · Viewer · Tools"]
        IVM[InspectorViewModel]
    end

    subgraph SV["Services (no UI dependencies)"]
        SCAN[ImageScanner<br/>drive walker]
        IDX[IndexCache<br/>binary index]
        WATCH[LibraryWatcher<br/>FileSystemWatcher + batching]
        THUMB[ThumbnailLoader<br/>SkiaSharp · EXIF orientation]
        SHELL[ShellThumbnails<br/>Windows COM, STA threads]
        FILES[FileOperations · JpegOrientation<br/>MetadataTools · ImageEditor]
        ANA[Analysis/*<br/>format · EXIF · LSB · DCT · embedded]
        VID[VideoEngine<br/>LibVLC, warmed up at startup]
    end

    subgraph DISK["Persistence"]
        JSON[(settings · albums · library<br/>JSON in %APPDATA%)]
        BIN[(index.bin<br/>%LOCALAPPDATA%)]
        UNDO[(undo backups)]
    end

    MW --> MWVM
    VG --> MWVM
    LV --> IVM
    MWVM --> SCAN & IDX & WATCH & THUMB & FILES & VID
    THUMB --> SHELL
    IVM --> ANA
    IDX --> BIN
    MWVM --> JSON
    FILES --> UNDO
```

**Data flow at startup**
1. The splash window shows while `IndexCache` loads `index.bin`, so the gallery opens with the last known state.
2. `ImageScanner` walks the drives on a background thread and applies only additions, removals and modified files. On the very first run it scans the user's Pictures and Desktop folders before anything else, so the gallery has content within a second or two.
3. `LibraryWatcher` takes over from there. It batches file system events and falls back to a full re-check when Windows reports a buffer overflow.
4. Thumbnails are decoded on demand, only for cards near the viewport, and released again when they scroll far away.

**State and persistence**
- All UI state lives in observable ViewModel properties. The ViewModel is split into partial classes per feature area, so each file stays readable without introducing artificial service boundaries.
- User data uses small, human-readable JSON files written atomically (temp file + rename). The image index uses a compact binary format, because it holds tens of thousands of entries and is read on every launch.
- Every destructive action records an undo entry, either a backup copy or a path mapping, before it touches the disk.

---

## Tech Stack & Key Decisions

| Layer / Area | Technology | Why it was chosen |
|---|---|---|
| Runtime | **.NET 8** (C# 12) | Long-term support, fast startup with ReadyToRun, and good native interop for Windows shell APIs. |
| UI framework | **Avalonia 11.3** | Cross-platform XAML with a Skia renderer and full control over custom panels. Chosen over WPF (Windows-only, older rendering stack) and over MAUI, whose desktop story and custom layout control were weaker for a gallery-style app. |
| MVVM | **CommunityToolkit.Mvvm** | Source generators replace hand-written `INotifyPropertyChanged` and command boilerplate, with no runtime reflection cost. |
| Image decoding | **SkiaSharp** (bundled with Avalonia) | Already in the process; supports native JPEG downscaled decoding (1/2, 1/4, 1/8), which is much faster than decoding at full size. |
| Exotic formats | **Windows Shell (IShellItemImageFactory)** | Gives HEIC, RAW, AVIF and video thumbnails using the codecs the user already has, instead of bundling large native libraries. |
| Video | **LibVLCSharp + LibVLC 3** | Plays almost anything without depending on the system's codecs. |
| Face recognition | **FaceAiSharp** (SCRFD + ArcFace on ONNX Runtime, CPU) | Runs entirely offline, with no cloud service or Python; the models are loaded only the first time a face search is used. Adds about 80 MB (the ArcFace model is 63 MB). |
| Metadata and forensics | **Custom parsers** (PNG, JPEG, GIF, BMP, WebP, ICO, TIFF/EXIF) | They have to tolerate tampered and malformed files and report byte offsets. General-purpose metadata libraries hide exactly the anomalies the analyzer needs to see. |
| Static analysis | **Semgrep** (custom rules) + SonarAnalyzer | Project-specific rules (async void, unbounded file reads, relative process paths) catch the bugs that matter for this codebase. |
| Packaging | PowerShell scripts, `dotnet publish` | Two options: a portable framework-dependent ZIP (~64 MB) and self-contained single-file builds. |

---

## Engineering Challenges & How They Were Solved

### 1. Memory and smoothness with 20,000+ images

- **Challenge:** Show a whole drive (21,000+ images in testing) in one scrollable masonry gallery without memory growing with the library size.
- **Root cause:** The straightforward approach creates one UI control per image and keeps every decoded thumbnail in memory, so memory grows with the library. Avalonia's built-in virtualizing panels are list- and grid-oriented and don't fit a masonry layout where every column has different heights.
- **Solution & trade-off:**
  - Wrote **`VirtualGallery`**, a custom panel that computes the full mosaic layout from the known aspect ratios but only realizes controls near the viewport, recycling them while scrolling.
  - Thumbnails are decoded at the card's on-screen width, rounded to multiples of 80 px so a small resize doesn't trigger a re-decode.
  - Thumbnails are released with **hysteresis**: the release distance is larger than the load distance, so scrolling back and forth doesn't thrash.
  - Rendering defaults to the CPU, which uses about 150 MB less than Direct3D.
  - **Trade-off:** the layout code is hand-written and has to handle group headers, keyboard navigation and focus quirks itself. For example, Avalonia's "bring into view" request would jump a single huge control back to the top.

### 2. Startup went from ~6 s to ~1.8 s

- **Challenge:** The app took around 6 seconds to show the gallery, even when nothing had changed on disk.
- **Root cause:** Measuring each phase showed four separate costs:
  - a fixed minimum splash duration;
  - JIT compilation of the large main window;
  - eager creation of rarely used views (settings, dialogs, the analysis window);
  - on first run, waiting for the whole system drive before showing anything.
- **Solution & trade-off:**
  - The splash minimum is now counted from when the splash appeared.
  - Added a `LazyView` control that builds dialogs and the analysis window on first use.
  - Release builds use **ReadyToRun**.
  - On first run, the Pictures folder is indexed first and the rest of its drive is walked afterwards without scanning it twice.
  - **Trade-off:** the published package is larger because of precompiled code. The viewer itself is intentionally *not* lazy: it hosts the native LibVLC view and many named controls, and deferring it moved the delay to the first photo open, which felt worse.

### 3. First video open took over 20 seconds

- **Challenge:** Opening the first video of a session froze the viewer for 20+ seconds on a cold disk.
- **Root cause:** On startup LibVLC scans its ~320 plugin DLLs to build a capability list. Without a cache file it repeats that scan every time.
- **Solution & trade-off:**
  - `VideoEngine` creates LibVLC once, on a background thread right after the window appears, with `--reset-plugins-cache` the first time. That writes `plugins.dat` next to the plugins, and later starts take tens of milliseconds.
  - Playback errors are contained in the viewer, so a broken file can't crash the app.
  - **Trade-off:** if the install folder isn't writable, the cache can't be written and the first video stays slow. The app checks this and keeps working without the cache.

**Also worth a look:**
- **Lossless rotation:** JPEGs are rotated by editing only the EXIF orientation tag (or inserting a minimal EXIF block), never by re-encoding.
- **Atomic file writes:** files are written to a temp file and then renamed.
- **Undo for batch renames that swap names:** renames go through temporary names first, so swapping names between files can be undone safely.

---

## Getting Started (Local Setup)

**Prerequisites**
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Windows 10/11 x64 for the full feature set. macOS and Linux run the core, but without HEIC/RAW/video thumbnails or printing.

**Build and run from source**

1. Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and check it with `dotnet --list-sdks` (an `8.0.x` line must appear).
2. Get the code:
   ```powershell
   git clone <repository-url>
   cd picatron
   ```
3. Restore the NuGet packages and build (Debug):
   ```powershell
   dotnet build src/Picatron
   ```
   The app lands in `src/Picatron/bin/Debug/net8.0/Picatron.exe`.
4. Run it (builds first if needed):
   ```powershell
   dotnet run --project src/Picatron
   ```
5. Run the tests:
   ```powershell
   dotnet run --project tests/Picatron.Tests
   ```

**Build troubleshooting**
- *"The process cannot access the file … Picatron.exe"* (MSB3021/MSB3027): Picatron is still open and locks its exe. Close it and build again.
- *MSB4062 "WriteProjectDataSliceTask could not be loaded … System.Runtime, Version=10.0.0.0"*: the C# Dev Kit extension for VS Code injects its own build targets into its terminals, and they need a .NET 10 MSBuild. `Directory.Build.props` turns that hook off when building with the .NET 8 SDK, so a fresh clone builds as is. If you still see it, build from a regular PowerShell window or install the .NET 10 SDK.
- *CA1416 warnings* about Windows-only APIs: the shell thumbnail code is marked Windows-only; if new warnings appear, guard the call with `OperatingSystem.IsWindows()`.

No `.env` file, API keys or external services are needed: everything runs locally. On first launch Picatron indexes your Pictures and Desktop folders first, then the rest of your drives; drives connected later are picked up automatically. Settings let you limit indexing to specific folders.

**Optional environment variable**

| Variable | Purpose |
|---|---|
| `PICATRON_STARTUP_LOG` | Path to a file where the app appends how many milliseconds the gallery took to show (startup profiling). |

**Build a release**

```powershell
# Portable ZIP for Windows x64 (needs the .NET 8 Desktop Runtime on the target machine)
powershell -ExecutionPolicy Bypass -File build/publish-portable.ps1   # → dist/

# Self-contained single-file builds (no .NET install needed)
./scripts/publish.ps1 -Runtimes win-x64,linux-x64,osx-arm64 -Version 1.0.0   # → artifacts/
```

**Where the app stores data:** `%APPDATA%\Picatron` (settings, albums, ratings and tags as JSON) and `%LOCALAPPDATA%\Picatron` (image index, undo backups). You can delete the index at any time; it is rebuilt.

---

## Project Structure

```
picatron/
├── src/Picatron/
│   ├── Controls/          # Custom controls: VirtualGallery (masonry virtualization), LazyView,
│   │                      #   DateRangePicker, EntropyChart, LogoMark
│   ├── Services/          # UI-independent logic: scanning, index, watcher, thumbnails,
│   │   │                  #   file operations, metadata, duplicates, editor, themes, video engine
│   │   └── Analysis/      # Forensic parsers: format detection, EXIF, LSB and JPEG-DCT
│   │                      #   steganalysis, embedded-content scanner
│   ├── ViewModels/        # MVVM state; MainWindowViewModel is split into partial classes per area
│   ├── Views/             # Avalonia XAML: main window, viewer HUD, dialogs, analysis window, splash
│   ├── Assets/            # Font Awesome icons, Pacifico title font, app icon,
│   │                      #   i18n/ translations keyed by the English text
│   └── L.cs               # UI language: L.T("text"), L.F($"{n} images"), {l:Tr 'text'} in XAML
├── tests/Picatron.Tests/  # Dependency-free test runner that generates its own test images
├── build/                 # Portable ZIP publishing script
├── catalog.md             # Change log: what each commit added, newest first
├── Directory.Build.props  # Build settings shared by all projects
├── scripts/               # Self-contained multi-platform publishing script
├── docs/                  # Screenshots and logo
└── .semgrep/              # Project-specific static analysis rules
```

---

## Testing & Quality Assurance

**Unit and integration tests:** 30 tests, all passing.

```bash
dotnet run --project tests/Picatron.Tests
```

The test project is a small console runner with no external dependencies. It **generates its own fixtures**: images with hidden LSB messages, ZIP files appended after the JPEG end, PE headers inside PNGs, suspicious metadata, and rotated and EXIF-oriented JPEGs. It then checks:
- the analyzers;
- lossless rotation;
- metadata stripping;
- perceptual duplicate grouping;
- natural sort order.

**Static analysis**

```bash
semgrep scan --config .semgrep/picatron.yml src
```

The custom rules flag `async void` outside event handlers, unbounded `File.ReadAllBytes`, relative executable paths in `Process.Start`, recursive deletes and undisposed Skia bitmaps. The codebase has also been reviewed with SonarAnalyzer for C#.

**UI checks:** UI flows were verified with an in-process Avalonia harness. It renders windows to bitmaps and drives the ViewModels; it lives outside this repo for now.

**Not set up yet:** there is no CI pipeline. Adding GitHub Actions is the first item on the roadmap.

---

## Roadmap & Future Improvements

1. **CI on GitHub Actions:** build, run tests and Semgrep on every push; attach the portable ZIP to tagged releases automatically.
2. **Bring the UI test harness into the repo:** turn it into a headless Avalonia test project so UI regressions are caught in CI.
3. **Cross-platform format support:** decode HEIC and RAW with libheif or LibRaw on macOS and Linux instead of relying on Windows codecs.
4. **More languages and an installer:** the UI already switches between English and Spanish from `Assets/i18n`; next are more languages and an MSIX or Velopack installer with auto-updates.

**Known limitations**
- HEIC, RAW and video thumbnails depend on the codecs installed on Windows.
- The DCT steganalysis only supports baseline (non-progressive) JPEG and doesn't detect histogram-preserving methods such as OutGuess. Its results are signals, not proof.
- No auto-update yet: releases are portable ZIPs.

---

## License & Contact

Picatron is **source-available, not open source**. It is licensed under the [PolyForm Strict License 1.0.0](LICENSE):
- ✅ You may use it for any **noncommercial** purpose: personal use, study, research, hobby projects, or use by charities, schools and public institutions.
- ❌ You may **not** use it commercially, **modify** it, create derivative works, or **redistribute** it.

For commercial licensing or any other permission, contact the author.

Third-party components keep their own licenses:
- Font Awesome Free icons: SIL OFL 1.1 (see `src/Picatron/Assets/FontAwesome/LICENSE.txt`).
- Pacifico font: SIL OFL 1.1 (see `src/Picatron/Assets/Pacifico/OFL.txt`).
- LibVLC: LGPL 2.1+.
- FaceAiSharp: MIT; ONNX Runtime: MIT; SixLabors.ImageSharp (pulled in by FaceAiSharp): Six Labors Split License.
- Face models: ArcFace (ONNX Model Zoo, Apache 2.0) and SCRFD (InsightFace, with its own license file in the NuGet package; InsightFace's pretrained models are offered for non-commercial research use). Review these terms before any commercial distribution.

Feedback, bug reports and ideas are welcome (pull requests are not accepted). Open an issue or reach out:
**LinkedIn:** _[your-profile](#)_ · **Portfolio:** _[your-site](#)_
