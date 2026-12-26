#!/usr/bin/env bash
set -euo pipefail

root="$(cd -- "$(dirname -- "$0")/.." && pwd -P)"
output="$root/dist/linux/JAM Dup Detector"

dotnet publish "$root/src/Desktop/Desktop.csproj" -c Release -r linux-x64 --self-contained true \
    --artifacts-path "$root/build/linux" -o "$output/app" -p:DebugType=None -p:DebugSymbols=false

chmod +x "$output/app/DupDetector"
install -m 755 "$root/packaging/linux/launcher.sh" "$output/JAM Dup Detector"
install -m 644 "$root/THIRD-PARTY-NOTICES.txt" "$output/THIRD-PARTY-NOTICES.txt"
install -m 644 "$root/LICENSE" "$output/LICENSE"
install -m 644 "$root/README.md" "$output/README.md"
if [[ -d "$root/docs/screenshots" ]]; then
    mkdir -p "$output/docs"
    cp -R "$root/docs/screenshots" "$output/docs/"
fi
printf '%s\n' "dist/linux/JAM Dup Detector/JAM Dup Detector"
