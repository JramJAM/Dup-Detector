# Repository Guidelines

## Project Structure

JAM Dup Detector shares one .NET 10 codebase across Windows and Linux.

- `src/Core/` handles scanning, image comparison, cleanup, and recovery.
- `src/Desktop/` contains the Avalonia UI, including AXAML views and theme handling.
- `assets/` holds icons and the bundled `JAM Themes.json` collection.
- `tests/` contains three executable test projects. Build and verification scripts live in `scripts/`, with the Linux launcher in `packaging/linux/`.

## Build, Test, and Run

Run commands from the repository root with the .NET 10 SDK. See [Development](docs/DEVELOPMENT.md) for platform prerequisites.

| Command | Purpose |
| --- | --- |
| `dotnet run --project src/Desktop -c Release` | Build and launch the desktop app. |
| `dotnet run --project tests/CoreTests -c Release` | Check scanning and file safety. |
| `dotnet run --project tests/VisualTests -c Release` | Check visual matches and image quality ranking. |
| `dotnet run --project tests/DesktopTests -c Release` | Exercise UI workflows and themes on a display. |
| `pwsh -File scripts/build-windows.ps1` | Build the portable app under `dist/windows/` on Windows. |
| `bash scripts/build-linux.sh` | Build the portable app under `dist/linux/` on Linux. |

For full verification, use Python 3.12+ to run `python scripts/verify.py` on Windows or `python3 scripts/verify.py` on Linux. Stage new files first. The verifier copies tracked files, treats build warnings as errors, runs all suites, and launches the extracted package.

## Coding Style

Indent C# with four spaces and AXAML with two. Use file-scoped namespaces, PascalCase for types and methods, and camelCase for parameters and locals. Keep nullable checks enabled. Follow the surrounding formatting.

## Testing and File Safety

All three suites must pass. There is no coverage percentage requirement. In CoreTests and VisualTests, name each `Run` case after the expected behavior, such as `restore refuses an occupied path`. Use `Check` for assertions.

Use generated images and temporary profiles. Test changed files and failed operations when editing cleanup logic. A failed recovery move must never trigger permanent deletion.

## Commits and Pull Requests

Use short imperative subjects, such as `Keep window input working with full-screen decorations`. Describe the behavior change, link related issues, and list checks run by platform. For UI changes, include screenshots with synthetic data. Review manual screenshots for privacy before updating `scripts/reviewed-screenshots.sha256`. Keep personal photos, logs, profiles, and scan results out of Git.
