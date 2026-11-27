#!/usr/bin/env python3
"""Adds a release to manifest.json (the plugin repository file Jellyfin reads).

usage: add_manifest_version.py VERSION ZIP_URL MD5 CHANGELOG
Newest version first; an existing entry for VERSION is replaced.
"""
import datetime
import json
import sys
from pathlib import Path

version, url, checksum, changelog = sys.argv[1:5]
path = Path(__file__).resolve().parent.parent / "manifest.json"
manifest = json.loads(path.read_text(encoding="utf-8"))
plugin = manifest[0]
plugin["versions"] = [v for v in plugin["versions"] if v["version"] != version]
plugin["versions"].insert(0, {
    "version": version,
    "changelog": changelog,
    "targetAbi": "12.0.0.0",
    "sourceUrl": url,
    "checksum": checksum,
    "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
})
path.write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
print(f"manifest.json: added {version}")
