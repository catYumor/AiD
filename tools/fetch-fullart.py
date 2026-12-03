#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""AiD · dwrg.wiki（第五人格 BWIKI）角色**全身立绘**抓取（一次性；程序运行时不联网）。

来源（2026-10 站点结构）：
  角色页模板 `{{角色立绘}}`（Template:角色立绘）固定渲染两张整图：
    - `File:<页面标题>立绘2.png` —— "无背景立绘"（透明底 cutout，首选）
    - `File:<页面标题>立绘.png`  —— "有背景立绘"（通常 4500×9000+ 的扫描大图）
  页面标题 = Category:求生者 / Category:监管者 的成员标题（部分带中文引号 “ ”）。
  直链由 MediaWiki API `prop=imageinfo&iiprop=url|size|mime` 给出，图片主机 patchwiki.biligame.com。

限速：所有请求串行，间隔 >= 1.2s；带 User-Agent + Referer；429/567/5xx 指数退避（3/8/20/40s）。
校验：Pillow 能解码、PNG/JPEG、高 >= 400px、高宽比 >= 1.15（偏竖）。

用法（工作目录任意）：
  python tools/fetch-fullart.py --probe      # 只查元数据（分类 + imageinfo），写 probe.json
  python tools/fetch-fullart.py --download   # 查元数据 + 逐张下载 + 校验，写 manifest.tsv / failures.txt
  python tools/fetch-fullart.py --verify     # 只校验已落盘文件
落点：%APPDATA%\\AiD\\images\\characters\\{survivors|hunters}\\full\\<slug>.png
      <slug> 与既有 144×144 图标同名（PoolImageCatalog.cs），所以两种图永远不会撞路径。
"""
import argparse
import hashlib
import io
import json
import os
import re
import ssl
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
CATALOG = ROOT / "Core" / "PoolImageCatalog.cs"
ART = ROOT / "artifacts" / "wiki-fullart"
DATA_DIR = Path(os.environ["APPDATA"]) / "AiD"
API = "https://wiki.biligame.com/dwrg/api.php"
WIKI = "https://wiki.biligame.com/dwrg/"
UA = "AiD-wiki-fullart/1.0 (single-user desktop tool; polite serial fetch; contact: local)"
PAUSE = 1.3                 # 秒；站点 567 限流阈值约 400ms，1.2s 是历史安全值
RETRY_DELAYS = [3, 8, 20, 40]
MIN_HEIGHT = 400
MIN_ASPECT = 1.15           # 高/宽

_last_request = 0.0


# --------------------------------------------------------------------------- HTTP

def _throttle():
    global _last_request
    wait = PAUSE - (time.time() - _last_request)
    if wait > 0:
        time.sleep(wait)
    _last_request = time.time()


def http_get(url, binary=False):
    """GET with throttle + retries. Returns bytes/text. Raises on final failure."""
    last = None
    for attempt in range(len(RETRY_DELAYS) + 1):
        if attempt:
            delay = RETRY_DELAYS[min(attempt - 1, len(RETRY_DELAYS) - 1)]
            print(f"    retry {attempt} in {delay}s ...", flush=True)
            time.sleep(delay)
        _throttle()
        req = urllib.request.Request(url, headers={"User-Agent": UA, "Referer": WIKI})
        try:
            with urllib.request.urlopen(req, timeout=90) as resp:
                raw = resp.read()
                return raw if binary else raw.decode("utf-8")
        except urllib.error.HTTPError as e:
            last = f"HTTP {e.code}"
            if e.code not in (429, 567, 500, 502, 503, 504):
                raise
        except Exception as e:  # noqa: BLE001 - 网络错误统一重试
            last = repr(e)
    raise RuntimeError(f"request failed after retries: {last} ({url})")


def api_get(params):
    query = urllib.parse.urlencode({**params, "format": "json", "formatversion": "2"})
    return json.loads(http_get(f"{API}?{query}"))


# --------------------------------------------------------------------------- catalog

def load_catalog():
    """从 PoolImageCatalog.cs 解析 (kind, name, slug)；与图标文件同名，保证不撞路径。"""
    text = CATALOG.read_text(encoding="utf-8-sig")
    pattern = re.compile(
        r'\["(?P<name>[^"]+)"\]\s*=\s*@"images[\\/]+characters[\\/]+'
        r'(?P<kind>survivors|hunters)[\\/]+(?P<slug>[^"]+?)\.png"'
    )
    out = []
    for m in pattern.finditer(text):
        out.append({
            "kind": "survivor" if m.group("kind") == "survivors" else "hunter",
            "name": m.group("name"),
            "slug": m.group("slug"),
        })
    if len(out) != 89:
        raise SystemExit(f"catalog parse expected 89 characters, got {len(out)}")
    return out


def norm_name(s):
    return re.sub(r'[“”"\'「」『』\s]', "", s or "")


# --------------------------------------------------------------------------- wiki

def category_titles(category):
    titles, cont = [], None
    while True:
        params = {
            "action": "query", "list": "categorymembers",
            "cmtitle": f"Category:{category}", "cmlimit": "500", "cmtype": "page",
        }
        if cont:
            params["cmcontinue"] = cont
        data = api_get(params)
        titles += [m["title"] for m in data.get("query", {}).get("categorymembers", [])
                   if m.get("ns") == 0]
        cont = data.get("continue", {}).get("cmcontinue")
        if not cont:
            break
    return titles


def imageinfo_batch(file_titles):
    """file_titles -> {file-title: imageinfo dict}; 50 per request (anon limit)."""
    info = {}
    for i in range(0, len(file_titles), 50):
        chunk = file_titles[i:i + 50]
        data = api_get({
            "action": "query", "prop": "imageinfo",
            "iiprop": "url|size|mime", "titles": "|".join(chunk),
        })
        for page in data.get("query", {}).get("pages", []):
            if page.get("missing") or "imageinfo" not in page:
                continue
            key = re.sub(r"^(File|文件):", "", page["title"])
            info[key] = page["imageinfo"][0]
        # 打印规范化映射，便于排查带引号的标题
        for n in data.get("query", {}).get("normalized", []):
            pass
    return info


def probe():
    chars = load_catalog()
    print(f"catalog: {len(chars)} characters", flush=True)

    survivors = category_titles("求生者")
    time.sleep(PAUSE)
    hunters = category_titles("监管者")
    print(f"categories: survivors={len(survivors)} hunters={len(hunters)}", flush=True)

    by_norm = {}
    for t in survivors + hunters:
        by_norm.setdefault(norm_name(t), []).append(t)

    missing_title = []
    for c in chars:
        candidates = by_norm.get(norm_name(c["name"]), [])
        exact = [t for t in candidates if norm_name(t) == norm_name(c["name"])]
        if not exact:
            c["title"] = None
            missing_title.append(c["name"])
        else:
            # 多个同名标题时优先无引号的那个
            c["title"] = sorted(exact, key=lambda t: (any(q in t for q in "“”"), len(t)))[0]

    file_titles = []
    for c in chars:
        if not c["title"]:
            continue
        for suffix in ("立绘2.png", "立绘.png"):
            file_titles.append(f"File:{c['title']}{suffix}")

    print(f"querying imageinfo for {len(file_titles)} files ...", flush=True)
    info = imageinfo_batch(file_titles)

    for c in chars:
        for variant, suffix in (("cutout", "立绘2.png"), ("bg", "立绘.png")):
            key = f"{c['title']}{suffix}" if c["title"] else None
            ii = info.get(key) if key else None
            c[variant] = ({
                "file": key, "url": ii["url"], "width": ii["width"], "height": ii["height"],
                "bytes": ii["size"], "mime": ii.get("mime"),
            } if ii else None)

    ART.mkdir(parents=True, exist_ok=True)
    (ART / "probe.json").write_text(
        json.dumps(chars, ensure_ascii=False, indent=1), encoding="utf-8", newline="\n")

    for kind in ("survivor", "hunter"):
        rows = [c for c in chars if c["kind"] == kind]
        no_title = [c["name"] for c in rows if not c["title"]]
        has2 = [c for c in rows if c["cutout"]]
        has1 = [c for c in rows if c["bg"]]
        only1 = [c["name"] for c in rows if not c["cutout"] and c["bg"]]
        neither = [c["name"] for c in rows if not c["cutout"] and not c["bg"]]
        bad2 = [c["name"] for c in has2
                if c["cutout"]["height"] < MIN_HEIGHT or c["cutout"]["height"] / c["cutout"]["width"] < MIN_ASPECT]
        print(f"[{kind}] total={len(rows)} 立绘2={len(has2)} 立绘={len(has1)} "
              f"only-bg={len(only1)} neither={len(neither)} bad2={len(bad2)} no-title={len(no_title)}")
        if only1:
            print("   only-bg:", "、".join(only1))
        if neither:
            print("   neither:", "、".join(neither))
        if bad2:
            print("   bad dims:", "、".join(bad2))
        if no_title:
            print("   no title:", "、".join(no_title))

    return chars


# --------------------------------------------------------------------------- download

def valid_image(data):
    try:
        im = Image.open(io.BytesIO(data))
        im.load()
        fmt, (w, h) = im.format, im.size
        return (fmt in ("PNG", "JPEG")) and h >= MIN_HEIGHT and h / w >= MIN_ASPECT, fmt, w, h
    except Exception as e:  # noqa: BLE001
        return False, str(e), 0, 0


def download(chars):
    manifest = ["kind\tname\twikiTitle\tvariant\timageFile\tsourceUrl\tsavedRelative\t"
                "bytes\tsha256\twidth\theight\tstatus"]
    failures = []
    counts = {"survivor": 0, "hunter": 0}

    for idx, c in enumerate(chars, 1):
        kind_dir = "survivors" if c["kind"] == "survivor" else "hunters"
        target = DATA_DIR / "images" / "characters" / kind_dir / "full" / f"{c['slug']}.png"
        rel = f"images\\characters\\{kind_dir}\\full\\{c['slug']}.png"
        target.parent.mkdir(parents=True, exist_ok=True)

        pick = None
        for variant in ("cutout", "bg"):
            meta = c.get(variant)
            if not meta:
                continue
            if meta["height"] < MIN_HEIGHT or meta["height"] / meta["width"] < MIN_ASPECT:
                continue
            pick = (variant, meta)
            break

        if not pick:
            reason = "无立绘文件" if not c["cutout"] and not c["bg"] else "立绘尺寸不合理"
            failures.append((c, reason))
            manifest.append(f"{c['kind']}\t{c['name']}\t{c['title']}\t-\t-\t-\t-\t0\t-\t0\t0\t{reason}")
            print(f"[{idx}/{len(chars)}] MISS {c['name']}: {reason}", flush=True)
            continue

        variant, meta = pick
        print(f"[{idx}/{len(chars)}] {c['name']} <- {meta['file']} "
              f"({meta['width']}x{meta['height']}, {meta['bytes']} B)", flush=True)
        try:
            data = http_get(meta["url"], binary=True)
        except Exception as e:  # noqa: BLE001
            failures.append((c, f"下载失败：{e}"))
            manifest.append(f"{c['kind']}\t{c['name']}\t{c['title']}\t{variant}\t{meta['file']}\t"
                            f"{meta['url']}\t{rel}\t0\t-\t0\t0\t下载失败")
            continue

        ok, fmt, w, h = valid_image(data)
        if not ok:
            failures.append((c, f"下载内容不是合法规格的图片：{fmt} {w}x{h}"))
            manifest.append(f"{c['kind']}\t{c['name']}\t{c['title']}\t{variant}\t{meta['file']}\t"
                            f"{meta['url']}\t{rel}\t{len(data)}\t-\t{w}\t{h}\t解码/尺寸不合格")
            continue

        # 有背景立绘通常是 4500×9000+ 的扫描图：太大，按最长边 1600 等比缩小后再落盘
        if variant == "bg" and h > 1600:
            im = Image.open(io.BytesIO(data))
            im = im.convert("RGB") if im.mode not in ("RGB", "RGBA") else im
            new_h = 1600
            new_w = max(1, round(w * new_h / h))
            im = im.resize((new_w, new_h), Image.LANCZOS)
            buf = io.BytesIO()
            im.save(buf, "PNG", optimize=True)
            data = buf.getvalue()
            w, h = new_w, new_h

        target.write_bytes(data)
        sha = hashlib.sha256(data).hexdigest()
        counts[c["kind"]] += 1
        manifest.append(f"{c['kind']}\t{c['name']}\t{c['title']}\t{variant}\t{meta['file']}\t"
                        f"{meta['url']}\t{rel}\t{len(data)}\t{sha}\t{w}\t{h}\tok")

    (ART / "manifest.tsv").write_text("\n".join(manifest) + "\n", encoding="utf-8", newline="\n")
    lines = ["（没有失败项）"] if not failures else [
        f"{c['kind']}\t{c['name']}\t{c['title']}\t{reason}" for c, reason in failures]
    (ART / "failures.txt").write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
    print(f"\nDONE survivors={counts['survivor']} hunters={counts['hunter']} failures={len(failures)}")
    for c, reason in failures:
        print(f"  FAIL {c['kind']}/{c['name']}: {reason}")


def verify():
    chars = json.loads((ART / "probe.json").read_text(encoding="utf-8"))
    bad, dims = [], []
    for c in chars:
        kind_dir = "survivors" if c["kind"] == "survivor" else "hunters"
        p = DATA_DIR / "images" / "characters" / kind_dir / "full" / f"{c['slug']}.png"
        if not p.exists():
            bad.append((c["name"], "missing"))
            continue
        try:
            with Image.open(p) as im:
                im.load()
                w, h = im.size
                fmt = im.format
            if fmt not in ("PNG", "JPEG") or h < MIN_HEIGHT or h / w < MIN_ASPECT:
                bad.append((c["name"], f"bad {fmt} {w}x{h}"))
            else:
                dims.append((c["kind"], c["name"], w, h, p.stat().st_size))
        except Exception as e:  # noqa: BLE001
            bad.append((c["name"], repr(e)))
    print(f"verified={len(dims)} bad={len(bad)}")
    for b in bad[:20]:
        print("  BAD", b)
    print("samples:", dims[:5])
    return bad


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--probe", action="store_true")
    ap.add_argument("--download", action="store_true")
    ap.add_argument("--verify", action="store_true")
    args = ap.parse_args()
    if args.probe:
        probe()
    elif args.download:
        download(probe())
    elif args.verify:
        verify()
    else:
        ap.print_help()
