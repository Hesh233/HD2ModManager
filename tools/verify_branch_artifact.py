"""Verify the local branch R27 dev candidate (stdlib + lupa, offline)."""
from __future__ import annotations

import hashlib
import json
import re
import struct
from pathlib import Path
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / "outputs" / "branch-r27-b2-20261201"
RECEIPT = OUTPUT / "build-receipt.json"
NAME = "[R27-B2]Chef-目标发现换unit骨架-开发候选"
FILE = "9ba626afa44a3aa3.patch_0"
PHYSICAL = 0x14950B033CEB3511
LUA_TYPE = 0xA14E8DFA2CD117E2


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def entries(raw: bytes) -> dict[int, bytes]:
    assert struct.unpack_from("<III", raw) == (0xF0000011, 1, 8), "patch header"
    assert struct.unpack_from("<QQ", raw, 80) == (LUA_TYPE, 8), "Lua type table"
    out = {}
    for i in range(8):
        row = 104 + 80 * i
        key, kind, at = struct.unpack_from("<QQQ", raw, row)
        size, stream, gpu = struct.unpack_from("<III", raw, row + 56)
        assert kind == LUA_TYPE and stream == gpu == 0 and at + size <= len(raw), f"resource {i}"
        assert struct.unpack_from("<II", raw, at) == (size - 8, 2), f"prefix {i}"
        out[key] = raw[at + 8:at + size]
    return out


def main() -> None:
    receipt = json.loads(RECEIPT.read_text(encoding="utf-8"))
    output = Path(receipt["output"])
    zpath = Path(receipt["zip"])
    with ZipFile(zpath) as zf:
        assert zf.testzip() is None, "zip CRC"
        assert sorted(zf.namelist()) == sorted([f"{NAME}/{FILE}", f"{NAME}/{FILE}.gpu_resources",
                                                f"{NAME}/{FILE}.stream", f"{NAME}/manifest.json"]), "zip contents"
        raw = zf.read(f"{NAME}/{FILE}")
    assert sha(zpath.read_bytes()) == receipt["zipSha256"], "zip hash"
    data = entries(raw)
    code = data[PHYSICAL]
    verification = json.loads((output / NAME / "bundle-verification.json").read_text(encoding="utf-8"))
    assert sha(code) == verification["physicalLuaSha256"], "physical Lua hash"
    assert len(code) + 8 <= 4 * 1024 * 1024, "Chef 4 MiB limit"
    text = code.decode("utf-8")
    for marker in ("BranchAdapter.new", "BranchOriginalInstall", "hd2-armor-target-retarget-v1",
                   "discover_then_bind_unit_and_skeleton", "solo_armor_retargeted",
                   "__hd2physbone_runtime", "runtime.fillPending = true", "不直接替换护甲 patch"):
        assert marker in text, f"missing marker: {marker}"
    adapter_at = text.index("-- === HD2ModManager_branch target-discovery retarget (dev candidate B2) ===")
    auto_at = text.index("-- ==== 自动安装 ====")
    assert adapter_at < auto_at, "adapter must be installed before auto-install"
    adapter = text[adapter_at:auto_at]
    for pattern in (r"spawn_unit\s*\(", r"set_model\s*\(", r"destroy_unit\s*\(", r"visibility\s*\("):
        assert re.search(pattern, adapter, re.IGNORECASE) is None, f"adapter direct armor write: {pattern}"
    module = (ROOT / "src" / "armor_target_retarget.lua").read_text(encoding="utf-8")
    for pattern in (r"U\.spawn_unit\s*\(", r"S\.Mesh\.visibility\s*\(", r"U\.destroy_unit\s*\(",
                    r"set_model\s*\(", r"bodygroup\s*\("):
        assert re.search(pattern, module, re.IGNORECASE) is None, f"direct armor replacement: {pattern}"

    from lupa.lua51 import LuaRuntime as Lua51
    from lupa.luajit21 import LuaRuntime as LuaJIT
    for vm in (Lua51, LuaJIT):
        vm(encoding=None).eval(b"function(s) assert(loadstring(s)) end")(code)

    verification = json.loads((output / NAME / "bundle-verification.json").read_text(encoding="utf-8"))
    assert verification["gameTested"] is False and verification["deployed"] is False
    assert verification["unchangedResources"] == {f"{k:016x}": sha(v) for k, v in data.items() if k != PHYSICAL}
    print(json.dumps({
        "result": "PASS",
        "zip": str(zpath),
        "physicalLuaBytes": len(code),
        "resources": len(data),
        "gameTested": False,
        "deployed": False,
    }, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
