"""Package the branch source, docs, tests and receipts into one local ZIP."""
from __future__ import annotations

import hashlib
import json
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipInfo, ZipFile

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "outputs" / "branch-source-20261201.zip"
RECEIPT = ROOT / "outputs" / "branch-source-20261201.json"
INCLUDE = [
    "README.md",
    "hd2-character-library-seamless-armor-vs-r27-20261201.md",
    "docs/armor-retarget-design.md",
    "docs/iteration-and-packaging.md",
    "src/armor_target_retarget.lua",
    "tests/engine_stub.lua",
    "tests/test_armor_target_retarget.py",
    "tests/test_branch_adapter_bind.py",
    "tools/setup_local_env.py",
    "tools/build_branch_patch.py",
    "tools/verify_branch_artifact.py",
    "tools/normalize_branch_mod.py",
    "tools/package_source_bundle.py",
    "outputs/local-env-provenance.json",
    "outputs/test01-packaging-20261201/test01-packaging-receipt.json",
    "outputs/test01-packaging-20261201/normalize-rekey-receipt.json",
    "runtime/r27/source/physical-r27.lua",
    "runtime/r27/source/original_patch_rigs.lua",
    "runtime/r27/source/build_r27.py",
    "runtime/r27/bundle-verification.json",
    "runtime/r27/README.md",
]
BUNDLE = ROOT / "outputs" / "branch-r27-b2-20261201"
for path in sorted(BUNDLE.rglob("*")):
    if path.is_file() and path.name in ("build-receipt.json", "bundle-verification.json",
                                        "physical-r27-with-retarget.lua"):
        INCLUDE.append(str(path.relative_to(ROOT)).replace("\\", "/"))


def main() -> None:
    missing = [p for p in INCLUDE if not (ROOT / p).is_file()]
    if missing:
        raise FileNotFoundError(missing)
    with ZipFile(OUT, "w", compression=ZIP_DEFLATED) as zf:
        for rel in INCLUDE:
            data = (ROOT / rel).read_bytes()
            info = ZipInfo("HD2ModManager_branch/" + rel, (2026, 12, 1, 0, 0, 0))
            info.compress_type = ZIP_DEFLATED
            zf.writestr(info, data)
    with ZipFile(OUT) as zf:
        if zf.testzip() is not None:
            raise ValueError("zip CRC failure")
    receipt = {
        "zip": str(OUT),
        "sha256": hashlib.sha256(OUT.read_bytes()).hexdigest(),
        "files": INCLUDE,
        "note": "source/docs/tests only; manager runtime and game patch are distributed separately",
    }
    RECEIPT.write_text(json.dumps(receipt, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"zip": str(OUT), "sha256": receipt["sha256"], "files": len(INCLUDE)},
                     ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
