#!/usr/bin/env python
"""One-off: add `fullImage` to the user's %APPDATA%\\AiD\\pools.json (AiD 1.0.45, data layer only).

Why: `MatchPoolsFile.Load` intentionally reads a missing `fullImage` as null (backward compatible),
so an existing pools.json would keep rendering icons in the character picker even though the files
exist. This script updates the file in place for the 53 survivors + 36 hunters, preserving every
other key / value and the original order (`id`, `name`, `image`, then `fullImage`).
Maps are untouched (no full-body art this round).

Safety:
  - copies pools.json to pools.json.bak-<timestamp> before writing;
  - only adds keys, never changes/removes existing ones;
  - reparses the new text and asserts semantic equality plus the exact number of added keys;
  - UTF-8 without BOM, CRLF, no trailing newline (same shape as System.Text.Json's writer).

Usage: python tools/apply-fullart-pools.py
"""
import json
import os
import shutil
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
MANIFEST = ROOT / "artifacts" / "wiki-fullart" / "manifest.tsv"
POOLS = Path(os.environ["APPDATA"]) / "AiD" / "pools.json"


def load_full_paths():
    full = {}
    with MANIFEST.open(encoding="utf-8-sig", newline="") as f:
        header = f.readline()
        for line in f:
            cols = line.rstrip("\r\n").split("\t")
            if len(cols) < 12 or cols[-1] != "ok":
                continue
            kind, name, _title, _variant, _file, _url, rel = cols[0], cols[1], cols[2], cols[3], cols[4], cols[5], cols[6]
            full[(kind, name)] = rel
    return full


def main():
    full = load_full_paths()
    print(f"manifest full-art ok entries: {len(full)}")
    text = POOLS.read_text(encoding="utf-8-sig")
    data = json.loads(text)

    added = 0
    for kind, key in (("survivor", "survivors"), ("hunter", "hunters")):
        for item in data.get(key) or []:
            rel = full.get((kind, item.get("name")))
            if not rel or item.get("fullImage") or not item.get("image"):
                continue
            ordered = {}
            for k, v in item.items():
                ordered[k] = v
                if k == "image":
                    ordered["fullImage"] = rel
            if "fullImage" not in ordered:
                ordered["fullImage"] = rel
            item.clear()
            item.update(ordered)
            added += 1

    counts = {k: sum(1 for i in (data.get(k) or []) if i.get("fullImage"))
              for k in ("survivors", "hunters", "maps")}
    print(f"added fullImage: {added}; now survivors={counts['survivors']} "
          f"hunters={counts['hunters']} maps={counts['maps']}")

    out = json.dumps(data, ensure_ascii=False, indent=2).replace("\n", "\r\n")
    parsed = json.loads(out)
    assert parsed == data, "round-trip mismatch"
    assert counts["survivors"] == 53 and counts["hunters"] == 36 and counts["maps"] == 0, counts

    stamp = time.strftime("%Y%m%d-%H%M%S")
    backup = POOLS.with_name(f"pools.json.bak-{stamp}-fullart")
    shutil.copy2(POOLS, backup)
    POOLS.write_text(out, encoding="utf-8", newline="")
    print(f"backup: {backup}")
    print(f"written: {POOLS} ({len(out.encode('utf-8'))} bytes)")


if __name__ == "__main__":
    main()
