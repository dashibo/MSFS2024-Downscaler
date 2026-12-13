# DownScaler24K – by kobiwaldi

**Version 1.4.0** · Windows 10/11 (64-bit) · for Microsoft Flight Simulator 2024 and 2020

DownScaler24K makes the textures of your add-ons smaller – for example from 8K or 4K down to 2K – so the simulator needs less VRAM, loads faster and stutters less. It works on MSFS 2024 textures (KTX2) and MSFS 2020 textures (DDS).

**No colour loss, never larger.** Most add-on textures already contain the smaller sizes (mipmaps). DownScaler24K simply takes the matching smaller level out of the file – byte for byte, without recalculating or recompressing anything. A texture is only ever made smaller, never enlarged.

---

## Installation

Get the files from the [latest release](https://github.com/dashibo/MSFS2024-Downscaler/releases/latest). There are two ways:

- **Installer** – `DownScaler24K-Setup-<version>.exe`
  - Installs for your user account only, without administrator rights.
  - Adds a Start menu entry and, if you want, a desktop icon.
  - Run a newer setup over an installed version to update it: the setup recognises the installation and updates it in place. An open DownScaler24K is closed first – never while it is reducing, replacing or restoring. Settings, presets and backups are kept.
  - It does not install while Microsoft Flight Simulator is running, and it asks before replacing a newer version with an older one.
  - Uninstall under *Windows Settings → Apps → Installed apps*.
- **Portable** – `DownScaler24K.exe`
  - Put the file into any folder you can write to (for example `C:\Tools\DownScaler24K`) and start it.
  - Uninstall: delete the file.

No extra runtime is needed – everything is included in the exe. The first start can take a few seconds while Windows checks the file. The files are not code-signed, so Windows SmartScreen may ask once ("More info" → "Run anyway").

Settings are stored in `%AppData%\DownScaler24K`. They and your backups are kept when you uninstall; delete that folder too if you want to remove everything.

### Updates

- The app can look for a new version on GitHub. This is **off by default**: switch it on under *Settings → Updates*, or click *Check now* there.
- Nothing about you or your PC is sent – the app only reads the public release list, at most once a day.
- A new version is only shown. It is installed after you click *Update now* and confirm: the app downloads the new exe, checks it against the published SHA-256 checksum and restarts. Without a matching checksum nothing is replaced.

---

## How to use

1. **Choose a folder** – one add-on, or a whole folder with many add-ons (your Community folder, an add-on linker library …). Drag and drop works too. All add-ons inside, including subfolders and linked folders, are found and analysed. Add-ons without textures are not listed.
2. **Tick the add-ons** you want to reduce (with many add-ons).
3. **Choose a preset** – or a target size for each of the three categories:
   - *Exterior · colour*
   - *Exterior · normal/material*
   - *Cockpit*

   Built-in presets: Quality, Balanced, Save VRAM, AI traffic, All 4K / 2K / 1K / 512. You can save your own presets.
   Nothing is reduced until you have chosen deliberately – after every (re)read of a folder the choice starts empty.
4. **Choose the mode:**
   - **Copy – complete package** (default, the original stays untouched)
     - One add-on → `converted_<Name>\<Name>` next to it.
     - Many add-ons → a folder `converted` inside the chosen folder, with every add-on under its original name.
     - If the output folder already exists, the app refuses to start and shows this in red.
   - **Copy – as add-on mod** – a separate mod `zzz-downscaler24k-<Name>` that you put **next to** the original (Community folder or Addon Linker). It contains only the reduced textures with their `.json`/`.FLAGS` files, its own `layout.json` and a `manifest.json` that depends on the original and loads after it. The original stays unchanged and active; switch the mod on or off to compare. **After an update of the original, create the add-on mod again** – otherwise it covers new textures with old ones.
   - **Replace directly with backup** – the textures are replaced in place; the originals go into a backup and can be restored at any time on the *Backups* page.
   - **Replace directly without backup** – the textures are replaced in place and the originals are **overwritten for good**; nothing can be restored. Use it only for add-ons you can download again. The app shows a red warning and asks before it starts. All new files are written and checked first, so a cancelled run leaves the add-on untouched. Add-ons that already have a backup are restored first (single add-on, after asking) or skipped (many add-ons).
5. Click **Reduce**. You see the overall progress, the remaining time, the progress of the current add-on and the full path of every file being worked on. At the end, a summary shows what was done – every written file is checked.

If something is still missing (no preset chosen, no add-on ticked, output folder exists), clicking **Reduce** lists it and marks the controls concerned with a red **\***. If there is simply nothing to reduce with your choice, the button stays grey.

**Important:** with "Copy – complete package" keep only one version of an add-on active in the simulator – either the original or the reduced copy. An add-on mod, in contrast, is meant to be active together with its original.

---

## Details

- **Lossless reduction:** textures with mipmaps are reduced by taking the stored smaller level – identical pixels, same format.
- **No colour shift, no "washed out" textures:**
  - The format, the sRGB/UNORM flag and the colour-space description (DFD) of every texture are kept exactly. MSFS 2024 stores even colour textures as UNORM and applies the gamma in the simulator.
  - Recalculating and compressing work in the texture's own colour space and never add a gamma/sRGB lift.
  - This was measured on real add-ons (brightness shift below 1 of 255) and is guarded by automated tests.
- **Textures without mipmaps** are recalculated in the correct colour space (sRGB, linear, normal maps; ambient occlusion in MSFS 2024 material textures like the simulator's compiler does) and compressed again in the same format. A minimal loss of quality is possible; the app shows how many textures are affected. Optionally, mipmaps can be generated for them.
- **Uncompressed textures** (RGBA8 etc.) keep their format when they are reduced. Optionally they can be compressed to BC7 / BC5:
  - This is off by default, takes a long time (about half a minute per 4K texture, depending on your processor) and asks for confirmation.
  - With the option on, you can also choose a size that keeps the resolution and only compresses.
  - Afterwards every compressed file is checked again: it must really be in BC format and smaller than before. Tiny textures that would not get smaller stay as they are.
- **Packed MSFS 2024 textures** (per-level packing used by some add-ons) are reduced losslessly as well by taking the stored levels. They cannot be recalculated – without a fitting level they stay unchanged.
- **Empty texture files** (0 bytes, as delivered in some add-ons) are taken over unchanged.
- `layout.json` and `manifest.json` are updated, so the simulator sees the correct file sizes.
- **Safety:**
  - Everything is written to a temporary folder first and only moved into place when complete.
  - Replacing is refused while the simulator is running.
  - If replacing fails half-way, everything is put back. An original that cannot be put back at that moment (locked file) stays safe in its backup and can be restored later on the *Backups* page.
  - Backups and add-on mods made by the app are never read in as add-ons again.
  - A texture that hangs is stopped after 3 minutes without progress, with an error message naming the file.
  - The run can be cancelled at any time. While it runs, the window cannot be closed – cancel the run first.
- **Backups page:** lists all backups and restores the originals with one click. Files changed after the replace (e.g. by an add-on update) are left alone. *Delete all backups* asks for confirmation first – after that, the originals are gone.

## Settings (gear icon)

- **Language:** automatic (Windows language), German or English.
- **Theme:** like Windows, light or dark.
- **Backup folder** for "Replace directly": automatic (on the same drive as the add-on) or a fixed folder. This can also be chosen directly on the main page.
- **Table columns:** right-click a column header to show or hide columns.
- **Troubleshooting:** optionally save a text report after every run.
- **Updates:** look for a new version at startup (off by default), *Check now*, and *Update now* when there is one.

## Support

DownScaler24K is free, without ads and without collecting data. If it saves you time or VRAM, you can buy me a coffee: **[ko-fi.com/devnull53891](https://ko-fi.com/devnull53891)**. The same link is in the app (bottom left, and under *Settings*).

## Known limits

- Textures with Basis Universal supercompression are not supported (they are listed as unreadable and stay unchanged).
- Oversized livery thumbnails are only pointed out; reducing them follows in a later version.

---

## Changelog

### v1.4.0 – 13 December 2026

**New**
- Fourth mode **"Replace directly without backup"**: the textures are replaced in place and the originals are overwritten for good – no backup, no restore, no extra disk space for the originals.
  - A red warning is shown as soon as the mode is chosen, and the app asks before it starts (preselected: *No*).
  - All new files are written and checked first; a cancelled run leaves the add-on untouched. Then each original is replaced in one step, and `layout.json` / `manifest.json` are updated.
  - If replacing stops half-way (for example a locked file), the files replaced so far stay reduced, the rest stays original, and `layout.json` matches what is really in the add-on.
  - Not while the simulator is running. Add-ons with an existing backup are restored first (single add-on, after asking) or skipped (many add-ons).

### v1.3.2 – 11 December 2026

**Fixed**
- **Material textures without mipmaps (MSFS 2024):** when a COMP texture (ambient occlusion, roughness, metal) had to be recalculated, the ambient-occlusion channel was averaged differently from the simulator's own texture compiler, so shading at hard light/dark edges came out slightly too dark. It is now averaged the same way; measured against the makers' own mipmaps the difference dropped from about 17 to 4 of 255 at such edges.
- Roughness and metal, colour textures, normal maps and all textures with mipmaps (reduced losslessly) are unchanged. MSFS 2020 textures are unchanged as well.

### v1.3.1 – 6 December 2026

**New – installer**
- Recognises an installed version and updates it in place, with its own "Ready to update" page. Folder and desktop icon are taken over; settings, presets and backups are kept.
- An open DownScaler24K is closed before updating – but never while it is reducing, replacing or restoring; then the setup waits and offers *Retry*.
- Does not install while Microsoft Flight Simulator 2020 or 2024 is running (checked at the start and again right before files are replaced).
- Asks before replacing a newer installed version with an older one.
- A silent update (`/VERYSILENT`) restarts the app if it had to close it. Uninstalling closes an open app first.

**Fixed**
- The window could be closed in the middle of a run, for example while originals were being replaced, which could leave an add-on half done. It now stays open until the run is finished or cancelled.

### v1.3.0 – 6 December 2026

**New**
- **Update check and self-update over GitHub Releases.**
  - Off by default; switch it on under *Settings → Updates* or use *Check now*.
  - A new version is shown in a bar at the top; *Update now* downloads it, checks its SHA-256 checksum and restarts the app.
  - Nothing about you or your PC is sent.
- **Installer** (`DownScaler24K-Setup-<version>.exe`): per-user setup without administrator rights, with Start menu entry, optional desktop icon and uninstall entry. The single `DownScaler24K.exe` stays available as the portable version.
- **Support button:** a Ko-fi link at the bottom of the navigation and under *Settings*.

**Changed**
- Releases now contain `DownScaler24K.exe`, its checksum file and the installer instead of a zip.

### v1.2.1 – 3 December 2026

Bug-fix release after a full review of the program logic. Updating is recommended, especially if you use "Replace directly with backup".

**Fixed – replacing and backups**
- If replacing failed half-way and an original could not be put back (locked or read-only file), the backup holding that original was deleted. The backup now stays and can be restored later.
- Own settings for single textures (right-click) were lost when an already reduced add-on was restored and replaced again in one go.
- A backup folder that would put the backup inside the add-on itself is refused.
- Backups lying inside the chosen folder were listed as add-ons. They are skipped now, like add-on mods made by the app.
- Two add-ons with the same folder name could share one backup folder when replaced within the same second.
- The free-space check now counts the originals when the backup is on another drive.

**Fixed – textures**
- Uncompressed textures were compressed when reduced, even with the compress option off. They keep their format now.
- Tiny uncompressed textures (a few pixels) stopped the whole add-on when compressing; they are left as they are.
- Float textures were not reduced while the compress option was on.
- Very narrow textures (such as 1024×2) caused an error when recalculated.
- Some DDS files were read wrongly: mip count without its flag, 32-bit formats without alpha.

**Fixed – operation**
- With the compress option on, a size that keeps the resolution ("compress only") can be chosen by hand.
- A cancelled run said "nothing was written" although add-ons were already finished.
- The red "output folder exists" notice stayed after the folder had been deleted in Explorer.
- A cancelled first add-on left an empty `converted` folder that blocked the next run.
- Read-only original files blocked the complete copy.
- The preset box stayed empty when a category had no textures.
- A damaged settings file no longer loses presets and backup locations (it is kept as `settings.json.defekt`, and backups on all drives are found again).
- Smaller corrections in counts, hints and messages.

### v1.2 – 2 December 2026

**Changed**
- **"Copy – changed files only" is now "Copy – as add-on mod":** the output is a separate mod (`zzz-downscaler24k-<Name>`) to put next to the original, as in earlier Downscaler versions.
  - It contains only the reduced textures together with their `.json` and `.FLAGS` files. Without the `.json`, the simulator can show the texture as a magenta checkerboard.
  - It has its own `layout.json` (only its files) and its own `manifest.json`, which depends on the original and loads after it (`CUSTOM_SIMOBJECTS_PATCH`).
  - The original stays unchanged and active. With many mods, one add-on mod per mod is created.
- No more Community-folder warning for add-on mods – they are meant to sit next to the original.

### v1.1 – 2 December 2026

**New**
- Third mode **"Copy – changed files only"**: each add-on folder in the output contains only the reduced textures plus the matching `layout.json` and `manifest.json`, ready to copy over the original. It replaces the separate "Output content" choice, so all three modes are now in one list.
- **Own window buttons** (minimize, maximize/restore, close) in the light and the dark theme. They were missing on some systems (e.g. Windows 10). On Windows 11 the snap layouts still appear on the maximize button.

**Fixed**
- Maximized window: the title bar and the window buttons are no longer cut off at the top edge of the screen.

### v1.0 – 1 December 2026
First public version.


© kobiwaldi · Use at your own risk. Make sure you have a backup of add-ons you cannot download again.
