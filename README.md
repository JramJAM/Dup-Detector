# JAM Dup Detector

## Overview

JAM Dup Detector finds copies of a picture even when the filenames differ. Use **Exact files** for identical files. Choose **Visual matches** to include other versions of the same picture, such as a PNG saved as a JPEG, a smaller export or a more heavily compressed copy.

You can review matches yourself or let the app clean up extra copies automatically. **Move to Recovery** is the default. It keeps the files on the same drive for easy restore, so it uses the same disk space. **Delete permanently** removes the selected files without sending them to Recovery or the system trash. The app cannot undo permanent deletion.

## Getting Started

1. Open **JAM Dup Detector**. It starts in **Review** with no folder selected.
2. Select **Choose folder** and pick a local folder of pictures. Point to the folder name to see its full location.
3. Turn on **Include subfolders** if you also want to check folders inside that one.
4. Leave **Exact files** selected or open that menu and choose **Visual matches**. Select **Scan folder**. Scanning alone leaves everything in place. The bottom of the window shows the result.

For a first try, use a small folder with a few copies. Keep a separate backup of pictures you care about.

## How to Use

### Review the matches

Choose a group on the left to see pictures, names, locations, sizes and modification dates. Paths start at the folder you selected. Use the arrows to see additional pages when available. An **Exact match** means every byte is identical. A **Visual match** is an estimate. Review it carefully because small edits or important information inside a file can differ.

![Review showing three identical landscape images with one protected copy and two checked copies](docs/screenshots/review.png)

- **Keeping** marks the protected copy. Choose **Keep this** on another file to protect it instead. Check the **Select** boxes again after switching.
- Clear **Select** on any additional copies you want to leave in place.
- **Skip group** clears every check in that group. **Select extras** checks all copies except the protected one.
- To start over with one rule, choose **Oldest modified**, **Newest modified** or **Shortest path**, then select **Apply to all**. This resets all groups, including those you skipped. Exact mode starts with the oldest modification time. A tie goes to the first full path in character order.

### Choose a format or remove the worst version

Switch to **Visual matches** and scan again. For supported pictures, each card shows the detected format, width and height in pixels, file size and available compression information. **Compare** opens larger previews side by side. Use **Previous** and **Next** to see the other versions. Choose **Keep right version** to change your keeper or **Close** to leave the selection alone.

![Visual review with a PNG and two JPEGs. JPEG is preferred and only the lower-quality JPEG is selected](docs/screenshots/visual.png)

1. Under **Prefer**, leave **Any format** selected or choose an existing type to protect, such as JPEG, PNG or WebP. **Format takes priority over quality.** The app uses the keep rule among copies of that type. If none exists, the rule applies to the whole group. The app never converts a file.
2. **Best quality** favors more pixels, then a lossless encoding at equal resolution. It reads JPEG compression settings to estimate quality out of 100 and compares fine detail. A larger file can still be a lower-quality picture. An enlarged or previously compressed image can fool the estimate.
3. Turn on **Worst only** to select one lowest-ranked extra per group, excluding the keeper. Leave it off to select all extras. This option is available with **Best quality**. Choose **Apply to all** after changing the settings. Check the reason displayed above each group.

In the example, preferring JPEG keeps the JPEG estimated at 95/100. **Worst only** selects the JPEG estimated at 45/100 and leaves the PNG untouched. Without a format preference, the PNG would be protected at this resolution.

Groups marked **Review only** start unchecked. Inspect them and select individual extras yourself, or use **Select extras** or **Select worst**. You can override any suggestion. Switching matching modes clears the scan results.

### Confirm cleanup

After choosing files, pick the action at the bottom of the window. The count and size cover all groups.

- For a reversible cleanup, leave **Move to Recovery** selected. Choose **Review moves**. Check the list, then choose **Move to Recovery** or **Cancel**.
- For permanent removal, choose **Delete permanently**, then **Review deletions**. Check every **KEEP** and **DELETE** entry. Choose **Continue**, check the folder and total once more, and tick the acknowledgement only if you accept permanent loss. The final **Delete permanently** button applies to this selection once.

The app rechecks each pair before acting. If a move fails, the app never switches to permanent deletion. Scan again to see what remains.

### Run automatic cleanup

Select **Automatic**, check the folder and subfolder setting, and choose which copy to keep. Automatic cleanup starts a fresh scan. **It ignores manual selections and skipped groups.**

![Automatic cleanup with the newest copy protected and a repeating schedule selected](docs/screenshots/automatic.png)

Choose **Run once** or repeat after 1, 5, 15 or 60 minutes. Under **Extra copies**, choose what happens to the selected files. **Automatic** has its own keep rule and format settings.

![Automatic visual cleanup with the best quality rule, any format and recoverable moves](docs/screenshots/automatic-visual.png)

In **Visual matches**, check the risk warning and choose **Allow this run** before starting. Each pass checks the selected files against the protected copy again. Uncertain groups are skipped. Scan the same folder in **Review** to inspect them. **Worst only** selects one extra per group on each pass. Repeated passes can eventually remove every extra. Use **Run once** to stop after a single pass.

- **Move to Recovery** — Select **Start automatic cleanup**, check the folder and settings, then select **Start now**.
- **Delete permanently** — Select **Review automatic deletion**. Check the folder, subfolder setting, keep rule and schedule. Choose **Continue**, read the warning, tick the acknowledgement and select **Delete permanently**. This also applies to new matches found on later scans during this run. For example, with **Newest modified**, a new copy can cause the previous keeper to be deleted.

The first scan starts immediately. There are no prompts for individual pictures. The repeat interval starts after each pass finishes. A new folder or a new run defaults to Recovery and needs fresh permission for permanent deletion.

**Stop** cancels pending work. Completed moves stay in Recovery and completed deletions are permanent. Closing the app also ends the schedule. It never starts scanning at sign-in.

### Restore pictures

Only files moved to Recovery can be restored. Choose the **same starting folder** used for cleanup, even if the pictures were in subfolders. Select **Recovery**, check individual entries or choose **Select all**, then select **Restore selected**. This works after closing and reopening the app.

![Recovery showing two selected sample files and the Restore selected button](docs/screenshots/recovery.png)

The app returns pictures to their original locations. If a name is already in use, the existing file stays untouched and the saved copy stays in Recovery. Resolve the name conflict yourself and try restoring again.

### Change the appearance

The **sun** or **moon** beside the app name shows the current light or dark mode. Click it to switch to the other version of a paired theme. With an unpaired theme, the button switches to the opposite standard mode. Right-click or Shift-click the button to restore **System Default** and follow your desktop. High contrast takes priority.

Open the **palette** to see **Color themes**. The library starts with 13 themes, each with a light and a dark version.

![Color themes with Apple Dark selected, a System Default card and separate moon buttons for previewing each pair](docs/screenshots/appearance.png)

- Click the sun or moon **inside a card** to preview its other version. Your app colors stay the same. A fixed Light or Dark label means the theme has no available partner.
- Select a card to apply and remember the version on display. A check mark identifies the active version. Choose **Done** to return to your pictures.
- Use **Tab** to reach a card or its preview button. With a card focused, the arrow keys, **Home** and **End** move and apply the selection. **Enter** or **Space** activates the focused control. **Esc** cancels a removal or closes the dialog.

### Add, export or remove themes

Open **Color themes** and select **Add/remove themes**. Each version has its own row.

- Choose **Add themes…** to open a local JAM Theme Builder JSON theme or collection. The first successful import creates `User Themes.json` in your personal settings folder. The app skips identical copies and IDs already in your personal file. If a different version uses a built-in theme’s ID, your personal version takes priority. Import both linked versions to see them on one card. Choose **Close** to return to the picker.
- Use **…** beside a version to export that theme, both linked versions together or both separately. **Export collection…** saves the whole library. Choose a new filename or an empty folder. Existing files are left alone.
- Choose **Remove…**, then **Remove** to confirm. Removing the active version restores **System Default**. This edits the file that contains the version, including `app/assets/JAM Themes.json` for built-in colors. Removing a personal version reveals any built-in version with the same ID.

The picker reads both files each time it opens. Replacing `app/assets/JAM Themes.json` changes the built-in list and can bring back removed themes. Your personal file stays separate. Older combined collections stay on disk but no longer load automatically. Use **Add themes…** to bring back themes you want.

### Privacy and storage

The app stores your selection separately from your local theme collection. Imported themes keep their descriptions and extra fields. Check those details before sharing an export. Dup Detector does not add scan folders or picture names to theme files.

The app processes pictures locally. It does not upload them, send usage reports or save a scan history, thumbnail library or list of recent folders. **Activity** shows recent results and issues in memory. Choosing a folder again or closing the app clears that list.

Moved images remain inside a folder named `.jam-dup-recovery` in the selected folder. A separate folder for each batch preserves the original names and relative locations so the app can restore them. Scans skip these recovery folders. Leave them in place. Empty folders may remain after a restore.

Recovery is ordinary storage, without separate encryption. Anyone who can read that folder may see the pictures and names. Use a private local folder. Your operating system may remember folder picker activity, and any sharing, backup or sync software you already use can still copy files.

## System Requirements

- A 64-bit Windows 10 or 11 PC, or a modern x64 Linux desktop with Wayland, X11 or XWayland, glibc and fonts. Native Wayland needs a working EGL graphics driver. Linux requires a file system that supports safe moves without replacing existing files.
- Read access for scanning and permission to create folders and move files for cleanup or restore. Both portable builds include their own .NET runtime.
- Exact matching recognizes JPEG, PNG, GIF, BMP, TIFF, WebP, HEIC, HEIF and AVIF. The app checks the extension and file header. JPEG includes JPG, JPE and JFIF.
- Visual comparison supports still JPEG, PNG, WebP, BMP and GIF pictures up to 40 million pixels, 32,768 pixels per side and 96 MiB per file. Unsupported, animated and oversized pictures remain eligible for exact comparison. Some may have no preview.

## Installation

Open the [latest release](https://github.com/JramJAM/Dup-Detector/releases/latest). Under **Assets**, download the JAM Dup Detector **Windows ZIP** or **Linux tar.gz** for your computer. Extract the entire archive into a new folder. If you changed the built-in colors, back up your old `app/assets/JAM Themes.json` before replacing the app.

Keep the entire portable **JAM Dup Detector** folder together, including its lowercase **app** folder, documentation and license files. There is no installer.

- **Windows** — Open **JAM Dup Detector.exe** in the portable folder.
- **Linux** — Open **JAM Dup Detector** in the portable folder. Preserve executable permissions on the launcher and the program inside **app** when copying the folder. The app tries native Wayland when available and can fall back to X11 or XWayland at startup.

## Troubleshooting

- **The window won’t open on Wayland** — If your desktop also has XWayland, open a terminal in the portable folder and run `env -u WAYLAND_DISPLAY "./JAM Dup Detector"` to use XWayland for that launch.
- **A theme won’t load** — Choose a local JAM Theme Builder JSON file. Each file must fit within 16 MiB. Check that you can write to the file you want to change. If another window changed it, reopen the picker before trying again. If neither file loads, you can still use **System Default** and the standard light and dark modes.
- **No matches** — Check the starting folder and **Include subfolders**. Try **Visual matches** for resized or recompressed copies. Cropping, strong compression, changed colors or fine detail can prevent a match. If **Activity** reports too many possible matches, scan smaller folders.
- **A picture needs review** — Small or transparent pictures, extreme resizing, uncertain quality or competing matches can require a human decision. The app can miss a change. Compare originals before permanently deleting a version.
- **Files skipped** — Open **Activity**. Close programs editing or locking the pictures and scan again. Links, junctions, hard links, unreadable files and unrecognized image headers are skipped.
- **A move or deletion failed** — Check folder permissions. Close other programs working on the pictures and scan again. Cross-drive moves are skipped. On Linux, permanent deletion needs support for private temporary folders and safe file renaming. A shared Windows drive may lack this support.
- **Linux stopped unexpectedly during deletion** — A hidden folder starting with `.jam-dup-pending-` may still contain a picture beside its original location. Check its contents and move the picture back manually if needed. Scans skip these temporary folders.
- **Recovery looks empty** — Select the original starting folder, then select **Recovery** again. Check **Activity** for access problems.
- **Free space stayed the same** — Recovery still holds moved files. Size totals count file contents, and actual free space can differ.

---

JAM Dup Detector is source-available under the [MIT License with Commons Clause v1.0](LICENSE). Bundled components retain their [third-party licenses](THIRD-PARTY-NOTICES.txt).
