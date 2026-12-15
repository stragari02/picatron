# Picatron change catalog

Every commit, newest first, with what it added or changed. Read top to bottom to see how the
app grew. Add a new entry at the top with each commit (short hash, date, summary).

---

### e696960 · 2026-12-15 · "Desktop" is the desktop Windows shows
- When OneDrive backs up the Desktop, Windows shows `OneDrive\Desktop` on screen: that folder is now the **Desktop** shortcut (it was labeled "Desktop (OneDrive)").
- The old `%USERPROFILE%\Desktop` left behind is listed as **Local desktop**; other OneDrive desktops keep "Desktop (OneDrive)".

### 881846a · 2026-12-14 · Every desktop in the tree, restore to another folder
- Each desktop gets a labeled shortcut at the top of the folder tree: **Desktop** (local), **Desktop (OneDrive)** when OneDrive moved it (Desktop, Escritorio, Bureau…) and **Public desktop** when it holds images.
- OneDrive files that live only in the cloud are now indexed (they were skipped as reparse points); junctions and symbolic links are still skipped.
- Recycle bin: if an image can't go back to its folder (drive disconnected, folder Windows won't let you write to), a dialog explains why and asks for another folder or drive; it stays in the recycle bin until then.
- **Restore to another folder or drive…** in the selection bar and the context menu restores straight into a folder you pick, with a free name if one is taken.

### ad1f4c8 · 2026-12-14 · Drag selection like Explorer
- Press on an empty spot of the gallery and drag: a translucent accent rectangle follows the pointer and every card it touches is selected (the selection bar appears and works on them).
- **Ctrl** + drag toggles the touched cards against the previous selection, **Shift** + drag adds them. Past the top or bottom edge the view scrolls by itself (faster the further away), and a plain click on an empty spot unselects everything.
- Works everywhere the gallery is used (including **Find duplicates** groups), counting cards far from view from the layout, and in the Find copies / face results window.
- Pressing on a card still selects it or drags its files, as before.

### 71efd5f · 2026-12-14 · Find this face in other photos
- With one photo selected: right-click → **Find this face in other photos…** (also in the selection bar's More menu). It opens the Find copies window in face mode.
- The photo's faces are found and numbered, both as boxes on the image and as small crops. A click on either leaves a face out of the search.
- **Search** lists the photos in the chosen folder or drive where any chosen face appears with 90 % or more similarity (the model's same-person threshold), showing how many faces match. Results can be selected and acted on like any Find copies result.
- Recognition runs offline: FaceAiSharp (SCRFD detector + ArcFace embeddings on ONNX Runtime, CPU). The models are loaded on first use and add about 80 MB.
- Fix: the status after **Move to folder** was always in Spanish; it now follows the UI language.

### 5674773 · 2026-12-14 · Find copies: select results and act on them
- The searched image is never listed as its own copy, even when searching its own folder or reaching the same file by another path (compared by file identity).
- Results can be selected like gallery cards (click, Ctrl, Shift): they get the accent frame and check, and the main selection bar floats over the window with all its actions (rotate, rename, move, delete, rate, find copies…). Delete, F2, Ctrl+Z and 0–5 work too; Esc unselects, then closes.
- The list follows what the actions do: renamed or moved results update, deleted ones leave, modified ones reload their thumbnail. The gallery selection is put aside while the window is open and comes back on close.

### 47b4e38 · 2026-12-14 · Find copies of one image
- With one image selected: right-click → **Find copies of this image…** (also in the selection bar's More menu).
- A split window: the image and its basic information (name, folder, format, size, date, dimensions) on the left; on the right a browser for drives and folders (This PC, Pictures, Desktop, the image's folder, a path box, up one level, or the system picker).
- **Search** looks in the selected folder or drive (with or without subfolders) for files with the same name (any extension) and images that look more than 90 % alike, using the perceptual fingerprint. Results appear as they're found, most alike first, with thumbnails, the similarity and buttons to show them in the folder or open them; the search can be stopped.
- Fingerprints already in the index are reused and new ones are saved for next time.

### 7f69abe · 2026-12-14 · Catalog entry
- catalog.md entry for the folder drag and compare features.

### fe4b587 · 2026-12-14 · Drag folders and compare folders
- Tree folders can be dragged onto another folder to move them; Ctrl copies. A confirmation shows what moves where, the target lights up while dragging, and Ctrl+Z undoes it (an undone copy goes to the recycle bin).
- Images inside a moved folder keep their ratings, tags and albums; folders dragged in from Explorer are indexed.
- Indexed roots, Pictures and Desktop can be copied but not moved.
- New **Compare folders** (button next to the tree title, or right-click a folder → Compare with another folder…): the gallery shows folder A and folder B as two groups, and files the other folder also has get a translucent orange veil with a badge: *same name*, *identical* (same bytes) or *similar* (resized or re-encoded image).
- Buttons to select the duplicates of A or of B (e.g. to delete them), and options to include subfolders and to compare names only.

### fe7bb07 · 2026-12-10 · Change catalog
- Added this file: every commit with what it changed, newest first.

### 26b5719 · 2026-12-10 · Build fix for VS Code terminals
- `Directory.Build.props` turns off the C# Dev Kit build hook when building with the .NET 8 SDK; that hook needs a .NET 10 MSBuild and made `dotnet build` / `dotnet run` fail with MSB4062.
- Shell thumbnails are marked Windows-only (no more CA1416 warnings).
- README: step-by-step build, run and test instructions, plus build troubleshooting.

### 7427ce8 · 2026-12-10 · Portable builder fixes
- `build/publish-portable.ps1` is ASCII-only, so Windows PowerShell 5.1 no longer garbles its text on non-UTF-8 systems.
- The ZIP uses standard `/` entry paths (some unzip tools showed `\` paths as flat file names).
- INSTRUCTIONS.txt names the right data folders (`%APPDATA%` and `%LOCALAPPDATA%`).

### 68f5911 · 2026-12-10 · Recycle bin view
- New catalog **Catalogs → Recycle bin**: the images and videos in the Windows recycle bin, with their original name and folder.
- Restore them to their folder (with " (2)" if the name is taken) or delete them for good.
- Editing actions are disabled in that view, and the counter updates after deletes.
- Fix: reused gallery cards that landed in the same spot now reload their thumbnail.

### ae83757 · 2026-12-10 · Permanent delete with Ctrl
- Holding Ctrl in the delete confirmation switches it to "Delete permanently" (red button) instead of sending to the recycle bin.

### 64c7c35 · 2026-12-10 · New folders from the tree
- Create folders from the folder tree: button next to the title or right-click → New folder (name validation included).
- Right-click → Open in Explorer on tree folders.
- The media type filter hides when videos are turned off in Settings.

### 0865903 · 2026-12-10 · Media type filter
- New filter: All / Images / Videos.

### c352399 · 2026-12-10 · Card tooltip and scrollbar
- Removed the per-image tooltip.
- The gallery's vertical scrollbar can be grabbed and widens on hover (it was inside the window resize band).

### 46450a6 · 2026-12-10 · Hover details on cards
- Hovering a card shows its album (or folder) at the top left over a frosted dark veil on the top half.

### 490ffee · 2026-12-09 · OneDrive Desktop
- When OneDrive redirects the Desktop, the local `%USERPROFILE%\Desktop` is loaded too.

### 822b2d1 · 2026-12-03 · Spanish UI and hot-plug
- English and Spanish UI (Settings → Language).
- USB drives and memory cards are indexed when connected and leave the gallery when unplugged.
- Desktop folder pinned in the tree, translucent selection bar, Pacifico titles.

### 395a5bc · 2026-12-03 · PolyForm Strict license
- License changed from MIT to PolyForm Strict 1.0.0.

### f496840 · 2026-12-03 · License and README rewrite
- MIT license added (later replaced), README rewritten, LICENSE shipped in the portable ZIP.

### e014444 · 2026-12-03 · README screenshots
- English UI screenshots with a synthetic sample library.

### ff0c5e1 · 2026-12-03 · README in English
- README translated to English.

### fc9b23d · 2026-12-03 · App in English
- UI, code comments, messages and tests translated to English.

### ed8908a · 2026-12-03 · Semgrep
- Export no longer loads whole videos in memory; project-specific Semgrep rules.

### 2c06098 · 2026-12-03 · Sonar fixes
- Fixes from the SonarAnalyzer review.

### 59a3799 · 2026-12-03 · Faster startup, portable 0.1.0
- Startup from ~6 s to ~1.8 s (lazy dialogs, ReadyToRun, shorter splash).
- First portable version (0.1.0).

### b5f824f · 2026-12-03 · First-run indexing order
- On first run the Pictures folder is indexed before the rest of the drive.

### 39431b6 · 2026-12-03 · Modern main view
- Modern main view, glow transition and instant video start.

### cd9c05a · 2026-12-03 · Viewer HUD
- Viewer glow with the photo's colors, glass panels, thumbnail strip and zoom.

### 89f0d24 · 2026-12-03 · Date picker
- Custom date range picker, darker gallery, smaller selection buttons.

### 962eff3 · 2026-12-03 · New logo
- Sunset snapshot logo for the app, Windows icon and docs.

### 88507c3 · 2026-12-03 · Icons and side panel
- Font Awesome icons, new side panel, window dragging and catalogs by year.

### f07a95b · 2026-12-03 · .gitignore
- Ignores secrets, local data, tools and binaries.

### d62bfce · 2026-12-03 · Theme cleanup
- Removed a reference to another project in Theme.cs.

### b2256cd · 2026-12-03 · Themes and video player
- Color themes, splash window, video player and refreshed look.

### 4a57b2e · 2026-12-01 · Scroll jump fix
- Fixed the jump back to the first images; options with icons.

### cc8b3f2 · 2026-11-29 · Tests and publishing
- Test project, publishing script and README.

### 971b342 · 2026-11-29 · Dev mode and accessibility
- Extended dev mode (file analyzer), keyboard navigation and accessibility.

### 399104d · 2026-11-29 · More formats
- HEIC, RAW, AVIF, TIFF and video thumbnails through the Windows shell.

### d92984d · 2026-11-29 · Tools
- Drag and drop, clipboard, export, print, metadata cleaner, duplicate finder, editor and map.

### ce614a4 · 2026-11-29 · Ratings and tags
- Ratings, favorites and tags.

### 1af234d · 2026-11-29 · Viewer
- Pan while zoomed, full screen, slideshow, EXIF panel and compare.

### 539553b · 2026-11-29 · Search and filters
- Search and filters.

### 26189ce · 2026-11-29 · Virtualized gallery
- Virtualized gallery with sorting and a timeline.

### e672aad · 2026-11-29 · Index and watcher
- On-disk index, folder watching and settings.

### c0a348d · 2026-11-29 · EXIF orientation and undo
- EXIF orientation, lossless rotation and undo.

### aab174e · 2026-11-29 · Initial state
- First version of Picatron.
