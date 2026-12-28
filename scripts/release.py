"""Stage native downloads on a verified release tag. Never create or move tags."""
from datetime import datetime
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
from urllib.parse import quote

REPO = "JramJAM/Dup-Detector"
BASE = "repos/" + REPO
FORMATS = {"Windows": "zip", "Linux": "tar.gz"}


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def api(path, method="GET", **fields):
    args = ["gh", "api", BASE + path, "-X", method]
    body = None
    if fields:
        args += ["--input", "-"]
        body = json.dumps(fields).encode()
    return json.loads(subprocess.check_output(args, input=body))


def check_ref(tag, sha):
    require(re.fullmatch(r"[0-9]{8}|v[0-9]+\.[0-9]+\.[0-9]+", tag), "Unexpected release tag")
    repo = api("")
    require(repo.get("visibility") == "public" and repo.get("private") is False
            and repo["full_name"] == REPO and repo["default_branch"] == "main", "Repository changed")
    require(api("/commits/main")["sha"] == sha, "Only the current main revision may ship")
    ref = api("/git/ref/tags/" + tag)["object"]
    if ref["type"] == "tag":
        ref = api("/git/tags/" + ref["sha"])["object"]
    require(ref["type"] == "commit" and ref["sha"] == sha, "Tag changed")


def names(date):
    datetime.strptime(date, "%Y%m%d")
    return {os_name: f"JAM-Dup-Detector-{os_name}-{date}.{ext}" for os_name, ext in FORMATS.items()}


def marker(sha):
    return f"<!-- portable {sha} -->"


def check_draft(draft, tag, sha, date):
    require(draft["draft"] is True and draft["tag_name"] == tag and draft["name"] == date
            and draft["target_commitish"] == sha and draft["body"] == marker(sha)
            and not draft["prerelease"], "Conflicting release or draft")
    allowed = set(names(date).values())
    require(all(asset["name"] in allowed for asset in draft["assets"]), "Unexpected draft assets")


def prepare(tag, sha, date):
    names(date)
    require(tag == date or tag.startswith("v"), "Date tag must match the local publication date")
    runs = api(f"/actions/workflows/portable.yml/runs?event=push&branch=main&head_sha={sha}")
    require(runs["workflow_runs"] and runs["workflow_runs"][0]["conclusion"] == "success",
            "Wait for successful main checks and rerun this workflow")
    matches = []
    page = 1
    while True:
        releases = api(f"/releases?per_page=100&page={page}")
        matches.extend(r for r in releases if r["tag_name"] in (date, tag) or r["name"] == date)
        if len(releases) < 100:
            break
        page += 1
    require(len(matches) <= 1, "Multiple matching releases")
    draft = matches[0] if matches else api("/releases", "POST", tag_name=tag, name=date,
                                           target_commitish=sha, body=marker(sha), draft=True)
    check_draft(draft, tag, sha, date)
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as stream:
        print(f"release={draft['id']}\ndate={date}", file=stream)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def stage(draft, date):
    platform = "Windows" if sys.platform == "win32" else "Linux"
    file = Path("dist/packages") / f"JAM Dup Detector-{platform}-dev.{FORMATS[platform]}"
    expected = digest(file)
    require(Path(str(file) + ".sha256").read_text("utf-8").strip() == f"{expected}  {file.name}",
            "Local archive digest mismatch")
    name = names(date)[platform]
    existing = [a for a in draft["assets"] if a["name"] == name]
    # Only replace this platform's file on our own unpublished, revision-bound draft.
    for asset in existing:
        subprocess.run(["gh", "api", "-X", "DELETE", f"{BASE}/releases/assets/{asset['id']}"], check=True)
    url = f"https://uploads.github.com/{BASE}/releases/{draft['id']}/assets?name={quote(name)}"
    asset = json.loads(subprocess.check_output(["gh", "api", url, "-X", "POST",
                       "-H", "Content-Type: application/octet-stream", "--input", str(file)]))
    require(asset["name"] == name and asset["digest"] == "sha256:" + expected, "Upload mismatch")


def downloads(release, date):
    assets = release["assets"]
    require(len(assets) == 2 and {a["name"] for a in assets} == set(names(date).values()),
            "Both native archives are required")
    checksums = []
    with tempfile.TemporaryDirectory() as tmp:
        for asset in sorted(assets, key=lambda a: a["name"]):
            file = Path(tmp) / asset["name"]
            with file.open("wb") as stream:
                subprocess.run(["gh", "api", "-H", "Accept: application/octet-stream",
                                f"{BASE}/releases/assets/{asset['id']}"], stdout=stream, check=True)
            actual = digest(file)
            require(asset["state"] == "uploaded" and file.stat().st_size == asset["size"] > 0
                    and asset["digest"] == "sha256:" + actual, "Download mismatch")
            checksums.append(f"{actual}  {file.name}")
    return "\n".join(checksums)


def main(command):
    tag, sha = os.environ["GITHUB_REF_NAME"], os.environ["GITHUB_SHA"]
    require(os.environ["GITHUB_EVENT_NAME"] == "push" and os.environ["GITHUB_REPOSITORY"] == REPO
            and os.environ["GITHUB_REF"] == "refs/tags/" + tag, "Expected a release tag push")
    check_ref(tag, sha)
    if command == "prepare":
        from zoneinfo import ZoneInfo
        return prepare(tag, sha, datetime.now(ZoneInfo("America/New_York")).strftime("%Y%m%d"))
    date = os.environ["RELEASE_DATE"]
    path = "/releases/" + str(int(os.environ["RELEASE_ID"]))
    draft = api(path)
    check_draft(draft, tag, sha, date)
    if command == "stage":
        return stage(draft, date)
    require(command == "publish", "Unknown command")
    sums = downloads(draft, date)
    check_ref(tag, sha)
    current = api(path)
    check_draft(current, tag, sha, date)
    require([(a["id"], a["digest"]) for a in current["assets"]] ==
            [(a["id"], a["digest"]) for a in draft["assets"]], "Draft changed")
    body = (f"JAM Dup Detector for Windows and Linux x64. Extract the full archive before opening "
            f"the launcher. Keep the app directory beside it.\n\nRevision {sha}\n\nSHA-256\n\n~~~\n{sums}\n~~~")
    published = api(path, "PATCH", draft=False, body=body, make_latest="true")
    require(not published["draft"] and downloads(published, date) == sums, "Published downloads changed")
    print(published["html_url"])


if __name__ == "__main__":
    main(sys.argv[1])
