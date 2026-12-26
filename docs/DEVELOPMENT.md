# Development

Both desktop builds share the .NET 10 code in `src/Core` and `src/Desktop`. Install a .NET 10 SDK with NuGet access for the initial restore. Run the commands from the project root. Build on Windows x64 with PowerShell 7 or on Linux x64 with Bash. Use separate clones on separate operating systems or specify a platform-specific `--artifacts-path` for builds and tests on a shared checkout.

## Test and run

```sh
dotnet run --project tests/CoreTests -c Release
dotnet run --project tests/DesktopTests -c Release
dotnet run --project src/Desktop -c Release
```

The core suite creates temporary synthetic PNGs. Link coverage uses Windows PowerShell on Windows and ln on Linux. The desktop suite needs a display. On a Linux build machine, prefix its command with `xvfb-run -a` and install the X11 libraries, fonts, Fontconfig and Xvfb. The desktop test invokes the application controls and injects a temporary folder instead of opening the operating system picker. The repeat interval is shortened for the test. Neither suite needs a real picture library.

Pass a folder such as `-- build/captures` after the desktop test command to capture the three dark-mode views. Use an isolated profile. Review each resulting image for private details before including it in documentation.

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

Each recovery batch uses a random directory and the original relative paths. The engine stores no manifest, database or absolute original paths on disk. Restore refuses occupied output paths. Avoid concurrent edits during cleanup. Linux file locking is advisory, and another program can ignore it.

Permanent deletion has its own confirmation and engine entry point. Permission lasts only for the confirmed plan or running automatic session. Repeated passes check the selected directory identity before scanning and before cleanup. A failed Recovery operation cannot enter this code path.

Windows sets the deletion disposition on the verified file handle. Linux moves one entry at a time to a private directory beside its source and verifies the staged file, keeper and parent directories again before removing the entry. On failure it attempts a non-overwriting rollback. Abrupt termination or a conflicting new file can leave the staged picture in a reserved hidden folder. Never delete those folders during tests or maintenance without first checking the contents.

Keep all review and activity details local to the running window. Never add private pictures, path lists, logs, real scan results or test profiles to version control. Use generated fixtures for tests and manual captures.
