# Development

Both desktop builds share the .NET 10 code in `src/Core` and `src/Desktop`. Install a .NET 10 SDK with NuGet access for the initial restore. Run the commands from the project root. Build on Windows x64 with PowerShell 7 or on Linux x64 with Bash. Use separate clones on separate operating systems or specify a platform-specific `--artifacts-path` for builds and tests on a shared checkout.

## Automated checks and development packages

Use Git, Python 3.12 or newer, and the .NET 10 SDK on PATH. Windows also needs PowerShell 7 and an interactive desktop. Linux needs an ordinary user, the desktop libraries, Xvfb, xauth and xwininfo (x11-utils on Ubuntu). Allow access to NuGet for security advisories and version checks.

| Command | What runs |
| --- | --- |
| `python scripts/verify.py` | Native Windows checks and ZIP |
| `python3 scripts/verify.py` | Native Linux checks and tar.gz |
| `python scripts/verify.py --both` | From Windows, Linux in the default WSL 2 distribution, then Windows |

The script copies the current contents of Git-tracked files, including local edits. Stage new source files first. Both platforms use the same snapshot. The script builds in temporary folders, treats build warnings including NuGet audit findings as errors, runs all three suites and reports available package updates. It builds a self-contained archive, extracts it outside the source tree, checks resources and starts the extracted launcher with a temporary profile. Linux uses a private X11 display. Windows briefly shows test windows.

Each successful platform replaces its own development archive and SHA-256 file in `dist/packages/`. Check the final command status before using either file. A failed platform may leave a previous archive in place. These builds do not publish anything. Release work still requires a reviewed clean revision, privacy and upgrade checks, and verification of published downloads.

### GitHub and cost controls

**Portable checks** runs on main pushes, pull requests to main, a Tuesday schedule and manual dispatch. Every job requires the original repository, explicit public visibility and a false private flag before GitHub assigns a standard runner. Missing metadata skips the job. Use the local commands above for private work or to keep the development packages. Hosted builds discard the archives when the job finishes. The workflows do not use Actions artifact storage or build caches.

CodeQL analyzes C#, Python and Actions workflows. Dependency review checks pull requests. NuGet auditing includes transitive packages. Weekly and manual runs compare direct dependencies and pinned actions with upstream releases and report updates in the Linux job summary. Review compatible updates together and retain full commit pins. Dependabot alerts stay enabled. Dependabot update jobs have separate runner rules and cannot use these visibility checks.

The package tests verify a simulated program-folder replacement with an isolated existing profile. For new screenshots, review each image for private information before recording its SHA-256 and basename in `scripts/reviewed-screenshots.sha256`. An unexpected screenshot stops the build.

### Release workflow

Only an explicitly requested new release tag triggers **Publish portable downloads**. Use the local date in `YYYYMMDD` format. The workflow also recognizes semantic version tags such as `v1.2.3` and uses the Eastern US publication date for the title and filenames. A manual development build cannot publish. The tag must resolve to the current main revision with a successful Portable checks push run. Review the manual, screenshots, security results and upgrade compatibility before tagging.

Both native jobs upload verified archives directly to a revision-specific GitHub draft. The final job checks the complete set, downloads and hashes both assets, publishes the draft with checksums and verifies both downloads again. Asset filenames use hyphens for portability. A failed build can leave an unpublished draft. Rerun the workflow on the same day for the same revision. It can replace its own draft assets only. Conflicting or already public releases stop automation. Use a separately reviewed in-place update for same-day published releases, preserving unrelated assets and the URL.

## Test and run

```sh
dotnet run --project tests/CoreTests -c Release
dotnet run --project tests/VisualTests -c Release
dotnet run --project tests/DesktopTests -c Release
dotnet run --project src/Desktop -c Release
```

The core suite creates temporary synthetic PNGs. Link coverage uses Windows PowerShell on Windows and ln on Linux. On Linux run as an ordinary user with a case-sensitive temporary directory, such as the default /tmp inside WSL 2. The desktop suite needs a display. It invokes the application controls and injects a temporary folder instead of opening the operating system picker. The repeat interval is shortened for the test. Neither suite needs a real picture library.

### Linux display checks

The shared desktop startup tries Avalonia's Wayland backend when `WAYLAND_DISPLAY` is set. It can fall back to X11 during initialization. A successful run with both displays available does not prove native Wayland support. Avalonia 12.2.2 requires `xdg_wm_base` version 3 or later. A WSLg session advertising only version 1 needs XWayland or a newer nested compositor.

- In a Wayland session with EGL, run `env -u DISPLAY WAYLAND_DEBUG=1 dotnet run --project tests/DesktopTests -c Release`. Verify the app title on an `xdg_toplevel` and rendered surface buffers. Use a private test profile and keep protocol traces out of Git. For a virtual display, point `WAYLAND_DISPLAY` at a private Weston socket.
- To test X11 by itself, use `env -u WAYLAND_DISPLAY xvfb-run -a dotnet run --project tests/DesktopTests -c Release` with the X11 libraries, fonts, Fontconfig and Xvfb installed.
- Check **Choose folder** and theme import separately on the target desktop. The compositor and desktop portal determine whether Avalonia uses a system or in-app picker.

The visual suite encodes its own pictures with SkiaSharp. It covers format detection, resizing, compression, orientation, localized edits, uncertain matches, preferred formats and stale files. Pass a folder such as `-- build/captures` after the desktop test command to capture the dark-mode views. Use an isolated profile. Review each resulting image for private details before including it in documentation.

## Color themes

Both platforms ship the same LF-encoded `assets/JAM Themes.json`. The package check pins its SHA-256 and compares the installed records with the extracted asset. When updating that collection, review the new IDs and update the expected hash and pair count in the tests.

Use a temporary profile for tests. On first launch the app creates `color-themes-v1.json` in its own local data folder. The versioned filename separates the new library from the old combined `appearance.dat`. Only a standard mode can migrate from that file. The new `appearance-v1.dat` preference is separate and protected with DPAPI on Windows. The `jamDefaultThemes` list records offered IDs so an upgrade can offer new variants without restoring removed ones. Exports omit this private list. Keep all profile files out of packages.

The JSON validation, pairing, previews and export conventions follow JAM Theme Builder. The desktop suite tests these locally, including malformed files, stale writes, profile migration, high contrast and keyboard selection. For an independent compatibility check, open single, paired and whole exports in Theme Builder and verify that saving preserves the theme records.

## Portable builds

```powershell
pwsh -File scripts/build-windows.ps1
```

```sh
bash scripts/build-linux.sh
```

The scripts publish to `dist/windows/JAM Dup Detector` and `dist/linux/JAM Dup Detector`. Both carry the app-specific runtime in `app/`. Windows uses the SDK GUI host with its DLL path adjusted. Linux uses a shell launcher. Preserve executable bits when copying to another file system.

To check a build, copy the entire portable folder to an isolated temporary directory outside the checkout. Start the top-level launcher from a different working directory. Verify the window, bundled runtime, manual, screenshots and both notice files, then close the window. Avoid placing personal data in the project or build folders.

## File safeguards

The scanner checks common image extensions and headers, groups by length, then uses SHA-256 and byte comparison. A cleanup plan has one protected keeper and an explicit target list. Before moving each target the engine checks identities, sizes, modification times, both byte streams and their scanned digest. It rejects reparse points, links and files with multiple hard links. It uses a Windows file handle rename or Linux renameat2 with no replacement. A failed rename has no copy-and-delete fallback.

Visual mode fingerprints one representative per byte-verified family. A compact color grid and aspect ratio narrow the search. Candidate pairs are decoded again in display orientation, mapped to the smaller resolution by area sampling and checked across the image and in small regions. Groups require direct agreement for every pair. A competing match outside a group makes it review-only. Dense collections have limits of 1,024 coarse candidates per search and 32 detailed comparisons per family. The scanner reports a limit and marks affected visual groups for review.

Visual actions require a plan from the scanned group. Both original digests and the direct visual comparison against the selected keeper are verified on the open handles. Unattended actions require the stronger verdict and fresh session consent. The app skips uncertain quality choices in automatic mode. A native decode may finish before cancellation takes effect.

Quality ranking uses pixel count and lossless encoding first. Within each tier the estimate uses local luminance detail, with known JPEGs in descending quantization quality order. JPEG estimates compare the luminance table against standard scaled tables. Custom tables may have no estimate. Equal ranks use ordinal paths. Higher detail can be caused by noise, and a lossless file can contain a previously degraded image.

Each recovery batch uses a random directory and the original relative paths. The engine stores no manifest, database or absolute original paths on disk. Restore refuses occupied output paths. Avoid concurrent edits during cleanup. Linux file locking is advisory, and another program can ignore it.

Permanent deletion has its own confirmation and engine entry point. Permission lasts only for the confirmed plan or running automatic session. Repeated passes check the selected directory identity before scanning and before cleanup. A failed Recovery operation cannot enter this code path.

Windows sets the deletion disposition on the verified file handle. Linux moves one entry at a time to a private directory beside its source and verifies the staged file, keeper and parent directories again before removing the entry. On failure it attempts a non-overwriting rollback. Abrupt termination or a conflicting new file can leave the staged picture in a reserved hidden folder. Never delete those folders during tests or maintenance without first checking the contents.

Keep all review and activity details local to the running window. Never add private pictures, path lists, logs, real scan results or test profiles to version control. Use generated fixtures for tests and manual captures.
