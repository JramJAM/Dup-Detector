"""Report updates without granting a bot permission to run outside visibility gates."""
import json
import os
from pathlib import Path
import re
import subprocess


def query(*args):
    return json.loads(subprocess.check_output(args))


pins = {}
for file in Path(".github").rglob("*.yml"):
    for action, sha, major in re.findall(
            r"uses: ([^/\s]+/[^/@\s]+)(?:/[\w-]+)?@([0-9a-f]{40}) # v(\d+)", file.read_text()):
        pins[action, sha] = major

updates = []
for (repo, sha), major in sorted(pins.items()):
    ref = f"v{major}" if repo == "github/codeql-action" else query(
        "gh", "api", f"repos/{repo}/releases/latest")["tag_name"]
    current = query("gh", "api", f"repos/{repo}/commits/{ref}")["sha"]
    if current != sha:
        updates.append(f"{repo} {ref} at {current}")

for project in sorted(Path(".").glob("*/*/*.csproj")):
    report = query("dotnet", "package", "list", "--project", str(project),
                   "--outdated", "--format", "json")
    for item in report["projects"]:
        for framework in item.get("frameworks", []):
            for pkg in framework.get("topLevelPackages", []):
                updates.append(f"{project} {pkg['id']} {pkg['resolvedVersion']} to {pkg['latestVersion']}")

summary = "## Dependency review\n\n" + ("\n".join("- " + line for line in updates) or "No updates found.")
print(summary)
if "GITHUB_STEP_SUMMARY" in os.environ:
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as stream:
        print(summary, file=stream)
if updates:
    print("::warning::Review available dependency updates in the job summary.")
