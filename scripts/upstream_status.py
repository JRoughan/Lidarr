"""Report the next upstream ref to integrate; never mutate the checkout or config."""

import json
import re
import urllib.request
from pathlib import Path


def target_for_release(manifest, release):
    tag = release.get("tag_name", "")
    match = re.fullmatch(r"v?(\d+)\.\d+\.\d+(?:\.\d+)?", tag)
    stable = not release.get("draft") and not release.get("prerelease") and match is not None
    reached_major = stable and int(match.group(1)) >= manifest["stopAtStableMajor"]
    return {
        "ref": "refs/tags/" + tag if reached_major else "refs/heads/" + manifest["branch"],
        "channel": "stable" if reached_major else "nightly",
        "stopNightlyAfterSuccessfulIntegration": bool(reached_major),
        "latestStableTag": tag,
        "lastIntegratedCommit": manifest["baseCommit"],
    }


def main():
    manifest = json.loads((Path(__file__).resolve().parents[1] / "spotarr-upstream.json").read_text())
    request = urllib.request.Request("https://api.github.com/repos/Lidarr/Lidarr/releases/latest",
                                     headers={"Accept": "application/vnd.github+json", "User-Agent": "Spotarr-upstream-check"})
    with urllib.request.urlopen(request, timeout=30) as response:
        release = json.load(response)
    print(json.dumps(target_for_release(manifest, release), indent=2))


if __name__ == "__main__":
    main()
