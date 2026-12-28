"""Exercise the publisher with local inputs only. No tags or network access."""
import hashlib
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import release as r

SHA = "a" * 40
DATE = "20260102"


def draft():
    return dict(id=1, draft=True, tag_name=DATE, name=DATE, target_commitish=SHA,
                body=r.marker(SHA), prerelease=False, assets=[
                    dict(id=i, name=name, size=3, state="uploaded",
                         digest="sha256:" + hashlib.sha256(b"abc").hexdigest())
                    for i, name in enumerate(r.names(DATE).values())])


class Publication(unittest.TestCase):
    def test_repository_and_ref_guards(self):
        repo = dict(full_name=r.REPO, default_branch="main", visibility="public", private=False)
        for change in ({"visibility": "private"}, {"visibility": "internal"}, {"visibility": None},
                       {"private": True}, {"private": None}, {"full_name": "fork"}):
            with patch.object(r, "api", return_value=repo | change), self.assertRaises(RuntimeError):
                r.check_ref(DATE, SHA)
        for tag_sha in (SHA, "b" * 40):
            with patch.object(r, "api", side_effect=[repo, {"sha": SHA},
                              {"object": {"type": "commit", "sha": tag_sha}}]):
                if tag_sha == SHA:
                    r.check_ref(DATE, SHA)
                else:
                    with self.assertRaises(RuntimeError):
                        r.check_ref(DATE, SHA)

    def test_draft_guards(self):
        for change in ({"draft": False}, {"target_commitish": "other"}, {"tag_name": "other"},
                       {"body": "unmanaged"}, {"assets": [{"name": "other"}]}):
            with self.assertRaises(RuntimeError):
                r.check_draft(draft() | change, DATE, SHA, DATE)
        with self.assertRaises(ValueError):
            r.names("20260230")
        with self.assertRaises(RuntimeError):
            r.downloads(draft() | {"assets": []}, DATE)
        with patch.object(r.subprocess, "run"), self.assertRaises(RuntimeError):
            r.downloads(draft(), DATE)

    def test_create_and_publish(self):
        env = dict(GITHUB_REF_NAME=DATE, GITHUB_SHA=SHA, GITHUB_EVENT_NAME="push",
                   GITHUB_REPOSITORY=r.REPO, GITHUB_REF="refs/tags/" + DATE,
                   RELEASE_DATE=DATE, RELEASE_ID="1")
        with tempfile.TemporaryDirectory() as tmp, patch.dict(os.environ, env):
            output = Path(tmp) / "out"
            os.environ["GITHUB_OUTPUT"] = str(output)
            with patch.object(r, "api", side_effect=[{"workflow_runs": [{"conclusion": "success"}]},
                                                      [], draft()]):
                r.prepare(DATE, SHA, DATE)
            self.assertIn("release=1", output.read_text())
            published = draft() | {"draft": False, "html_url": "mock release"}
            with patch.object(r, "check_ref"), patch.object(r, "api", side_effect=[
                    draft(), draft(), published]) as api, patch.object(
                    r.subprocess, "run", side_effect=lambda *a, **kw: kw["stdout"].write(b"abc")):
                r.main("publish")
                self.assertEqual(api.call_args.args, ("/releases/1", "PATCH"))
                for name in r.names(DATE).values():
                    self.assertIn(name, api.call_args.kwargs["body"])


if __name__ == "__main__":
    unittest.main()
