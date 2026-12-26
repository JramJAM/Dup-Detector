# JAM Dup Detector

## Overview

JAM Dup Detector finds identical image files, even when their names are different. It compares file sizes, checks the contents and verifies every matching byte. An edit, a resize or even a change to the information stored inside a picture makes it a different file.

You can review matches yourself or let the app clean up extra copies automatically. **Move to Recovery** is the default. It keeps the files on the same drive for easy restore, so it uses the same disk space. **Delete permanently** removes the selected files without sending them to Recovery or the system trash. The app cannot undo permanent deletion.

## Getting Started

1. Open **JAM Dup Detector**. It starts in **Review** with no folder selected.
2. Select **Choose folder** and pick a local folder of pictures. Point to the folder name to see its full location.
3. Turn on **Include subfolders** if you also want to check folders inside that one.
4. Select **Scan folder**. Scanning alone leaves everything in place. The bottom of the window shows the result.

For a first try, use a small folder with a few copies. Keep a separate backup of pictures you care about.

## How to Use

### Review the matches

Each group contains identical files. Choose a group on the left to see its pictures, names, locations, sizes and modification dates. Paths start at the folder you selected. Use the arrows to see additional pages when available.

![Review showing three identical landscape images with one protected copy and two checked copies](docs/screenshots/review.png)

- **Keeping** marks the protected copy. Choose **Keep this** on another file to protect it instead. Check the **Select** boxes again after switching.
- Clear **Select** on any additional copies you want to leave in place.
- **Skip group** clears every check in that group. **Select extras** checks all copies except the protected one.
- To start over with one rule, choose **Oldest modified**, **Newest modified** or **Shortest path**, then select **Apply to all**. This resets all groups, including those you skipped. The first scan favors the oldest modification time. A tie goes to the first full path in character order.

After choosing files, pick the action at the bottom of the window. The count and size cover all groups.

- For a reversible cleanup, leave **Move to Recovery** selected. Choose **Review moves**. Check the list, then choose **Move to Recovery** or **Cancel**.
- For permanent removal, choose **Delete permanently**, then **Review deletions**. Check every **KEEP** and **DELETE** entry. Choose **Continue**, check the folder and total once more, and tick the acknowledgement only if you accept permanent loss. The final **Delete permanently** button applies to this selection once.

The app rechecks each pair before acting. If a move fails, the app never switches to permanent deletion. Scan again to see what remains.

### Run automatic cleanup

Select **Automatic**, check the folder and subfolder setting, and choose which copy to keep. Automatic cleanup starts a fresh scan. **It ignores manual selections and skipped groups.**

![Automatic cleanup with the newest copy protected and a repeating schedule selected](docs/screenshots/automatic.png)

Choose **Run once** or repeat after 1, 5, 15 or 60 minutes. Under **Extra copies**, choose what happens to every exact match except the protected copy.

- **Move to Recovery** — Select **Start automatic cleanup**, check the folder and settings, then select **Start now**.
- **Delete permanently** — Select **Review automatic deletion**. Check the folder, subfolder setting, keep rule and schedule. Choose **Continue**, read the warning, tick the acknowledgement and select **Delete permanently**. This also applies to new matches found on later scans during this run. For example, with **Newest modified**, a new copy can cause the previous keeper to be deleted.

The first scan starts immediately. There are no prompts for individual pictures. The repeat interval starts after each pass finishes. A new folder or a new run defaults to Recovery and needs fresh permission for permanent deletion.

**Stop** cancels pending work. Completed moves stay in Recovery and completed deletions are permanent. Closing the app also ends the schedule. It never starts scanning at sign-in.

### Restore pictures

Only files moved to Recovery can be restored. Choose the **same starting folder** used for cleanup, even if the pictures were in subfolders. Select **Recovery**, check individual entries or choose **Select all**, then select **Restore selected**. This works after closing and reopening the app.

![Recovery showing two selected sample files and the Restore selected button](docs/screenshots/recovery.png)

The app returns pictures to their original locations. If a name is already in use, the existing file stays untouched and the saved copy stays in Recovery. Resolve the name conflict yourself and try restoring again.

### Privacy and storage

The app processes pictures locally. It does not upload them, send usage reports or save a scan history, thumbnail library or list of recent folders. **Activity** shows recent results and issues in memory. Choosing a folder again or closing the app clears that list.

Moved images remain inside a folder named `.jam-dup-recovery` in the selected folder. A separate folder for each batch preserves the original names and relative locations so the app can restore them. Scans skip these recovery folders. Leave them in place. Empty folders may remain after a restore.

Recovery is ordinary storage, without separate encryption. Anyone who can read that folder may see the pictures and names. Use a private local folder. Your operating system may remember folder picker activity, and any sharing, backup or sync software you already use can still copy files.

## System Requirements

- A 64-bit Windows 10 or 11 PC, or a modern x64 Linux desktop with X11 or XWayland, glibc, fonts and a folder picker. Linux requires a file system that supports safe moves without replacing existing files.
- Read access for scanning and permission to create folders and move files for cleanup or restore. Both portable builds include their own .NET runtime.
- Supported image types include JPEG, PNG, GIF, BMP, TIFF, WebP, HEIC, HEIF and AVIF. The app checks both the file extension and the beginning of the file. Some formats or very large images may show a file type instead of a preview.

## Installation

Keep the entire portable **JAM Dup Detector** folder together, including its lowercase **app** folder, documentation and license files. There is no installer.

- **Windows** — Open **JAM Dup Detector.exe** in the portable folder.
- **Linux** — Open **JAM Dup Detector** in the portable folder. Preserve executable permissions on the launcher and the program inside **app** when copying the folder.

## Troubleshooting

- **No matches** — Check the starting folder and **Include subfolders**. Pictures that look alike can have different file contents.
- **Files skipped** — Open **Activity**. Close programs editing or locking the pictures and scan again. Links, junctions, hard links, unreadable files and unrecognized image headers are skipped.
- **A move or deletion failed** — Check folder permissions. Close other programs working on the pictures and scan again. Cross-drive moves are skipped. On Linux, permanent deletion needs support for private temporary folders and safe file renaming. A shared Windows drive may lack this support.
- **Linux stopped unexpectedly during deletion** — A hidden folder starting with `.jam-dup-pending-` may still contain a picture beside its original location. Check its contents and move the picture back manually if needed. Scans skip these temporary folders.
- **Recovery looks empty** — Select the original starting folder, then select **Recovery** again. Check **Activity** for access problems.
- **Free space stayed the same** — Recovery still holds moved files. Size totals count file contents, and actual free space can differ.

---

JAM Dup Detector is source-available under the [MIT License with Commons Clause v1.0](LICENSE). Bundled components retain their [third-party licenses](THIRD-PARTY-NOTICES.txt).
