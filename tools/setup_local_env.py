"""Build the local-only minimal HD2ModManager_branch workspace.

Sources are read from the user's existing local files. Nothing is fetched from
the network and no git/github operation is performed.
"""
from __future__ import annotations

import hashlib
import json
from pathlib import Path
from shutil import copy2, copyfileobj
from zipfile import ZipFile

BRANCH = Path(__file__).resolve().parents[1]
MANAGER_ZIP = Path(
    r"I:\HD2SDK-CommunityEdition\anim_batch_mod\HD2ModManager\managerLocalTest"
    r"\非运行文件\打包输出\HD2ModManager 自定义骨架版本1.3 眨眼动画 "
    r"支持动作mod blender插件开发支持@肝败吓疯.zip"
)
R27_ROOT = Path(
    r"I:\HD2SDK-CommunityEdition\anim_batch_mod\HD2ModManager"
    r"\outputs\r27-original-format-20261129"
)
MANAGER_DIR = BRANCH / "manager" / "HD2ModManager"
R27_DIR = BRANCH / "runtime" / "r27"
# playback.zip is the single-normal reference playback template required by
# anim_batch_mod/playback_reference.py during single-skeleton animation packaging.
# Excluding it makes the GUI import roll back with "Missing single normal playback template".
SKIP_SUFFIXES = (
    "anim_batch_mod/presets/native-v15/arm-reference.patch_0",
)


def digest(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def unpack_manager() -> dict:
    if not MANAGER_ZIP.is_file():
        raise FileNotFoundError(MANAGER_ZIP)
    included: list[str] = []
    skipped: list[str] = []
    MANAGER_DIR.mkdir(parents=True, exist_ok=True)
    with ZipFile(MANAGER_ZIP) as zf:
        for info in zf.infolist():
            name = info.filename
            if not name.startswith("HD2ModManager/"):
                continue
            rel = name[len("HD2ModManager/"):]
            if not rel:
                continue
            if any(rel == s or rel.startswith(s + ".") for s in SKIP_SUFFIXES):
                skipped.append(rel)
                continue
            target = MANAGER_DIR / rel
            if info.is_dir():
                target.mkdir(parents=True, exist_ok=True)
                continue
            target.parent.mkdir(parents=True, exist_ok=True)
            with zf.open(info) as src, target.open("wb") as dst:
                copyfileobj(src, dst)
            included.append(rel)
    return {
        "source_zip": str(MANAGER_ZIP),
        "source_zip_sha256": digest(MANAGER_ZIP),
        "target": str(MANAGER_DIR),
        "included": sorted(included),
        "skipped_large_presets": sorted(skipped),
    }


def copy_r27() -> dict:
    if not R27_ROOT.is_dir():
        raise FileNotFoundError(R27_ROOT)
    R27_DIR.mkdir(parents=True, exist_ok=True)
    copied: list[str] = []
    for child in sorted(R27_ROOT.iterdir()):
        if not child.is_dir():
            target = R27_DIR / child.name
            copy2(child, target)
            copied.append(str(target.relative_to(BRANCH)))
            continue
        for src in sorted(child.rglob("*")):
            if src.is_file():
                target = R27_DIR / src.relative_to(R27_ROOT)
                target.parent.mkdir(parents=True, exist_ok=True)
                copy2(src, target)
                copied.append(str(target.relative_to(BRANCH)))
    return {
        "source_dir": str(R27_ROOT),
        "target": str(R27_DIR),
        "files": copied,
    }


def main() -> None:
    report = {
        "purpose": "local-only minimal HD2ModManager 1.3-named manager + R27 physics runtime",
        "network": False,
        "git": False,
        "manager": unpack_manager(),
        "r27": copy_r27(),
    }
    out = BRANCH / "outputs" / "local-env-provenance.json"
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"manager files: {len(report['manager']['included'])}")
    print(f"r27 files: {len(report['r27']['files'])}")
    print(f"provenance: {out}")


if __name__ == "__main__":
    main()
