"""Build the local branch R27 dev candidate from the existing R27 bundle.

No baseline patch is required: the 8 Lua resources are read from the local R27
production bundle, only the physical resource is extended with the target-
discovery unit/skeleton retarget module, then repacked and verified offline.
Nothing is deployed to the game and no network/github access is used.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import struct
import uuid
from datetime import datetime, timezone
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parents[1]
R27 = ROOT / "runtime" / "r27"
PATCH_DIR = R27 / "[R27]Chef-原版格式物理兼容-正式版"
PATCH = PATCH_DIR / "9ba626afa44a3aa3.patch_0"
PHYSICAL = 0x14950B033CEB3511
LUA_TYPE = 0xA14E8DFA2CD117E2
LIMIT = 4 * 1024 * 1024
NAME = "[R27-B2]Chef-目标发现换unit骨架-开发候选"
FILE = "9ba626afa44a3aa3.patch_0"
RETURN_ANCHOR = "return PhysBoneRuntime\n"
# B1 把适配器插在自动安装之后，install 包装器永远不会被调用，模块实际是死代码。
# B2 必须插在自动安装之前，安装时才会挂上目标发现与 unit/骨架重绑。
INJECT_ANCHOR = "-- ==== 自动安装 ====\n"


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def read_patch(path: Path) -> dict[int, bytes]:
    raw = path.read_bytes()
    if struct.unpack_from("<III", raw) != (0xF0000011, 1, 8):
        raise ValueError("unexpected R27 patch header")
    kind, count = struct.unpack_from("<QQ", raw, 80)
    if kind != LUA_TYPE or count != 8:
        raise ValueError("unexpected R27 Lua type table")
    out = {}
    for index in range(count):
        row = 104 + 80 * index
        key, typ, at = struct.unpack_from("<QQQ", raw, row)
        size, stream, gpu = struct.unpack_from("<III", raw, row + 56)
        if typ != LUA_TYPE or key in out or not (8 <= size <= LIMIT) or at + size > len(raw) or stream or gpu:
            raise ValueError(f"invalid Lua resource {index}")
        if struct.unpack_from("<II", raw, at) != (size - 8, 2):
            raise ValueError(f"invalid Chef prefix {index}")
        out[key] = raw[at + 8:at + size]
    return out


def write_patch(path: Path, resources: dict[int, bytes]) -> None:
    ids = sorted(resources)
    payloads = [struct.pack("<II", len(resources[k]), 2) + resources[k] for k in ids]
    data_start = (104 + len(ids) * 80 + 15) & ~15
    offsets, cursor = [], data_start
    for payload in payloads:
        offsets.append(cursor)
        cursor += len(payload)
    raw = bytearray((cursor + 15) & ~15)
    struct.pack_into("<III", raw, 0, 0xF0000011, 1, len(ids))
    struct.pack_into("<Q", raw, 32, len(raw))
    struct.pack_into("<QQII", raw, 80, LUA_TYPE, len(ids), 16, 16)
    for index, (key, payload, offset) in enumerate(zip(ids, payloads, offsets)):
        row = 104 + 80 * index
        struct.pack_into("<QQQ", raw, row, key, LUA_TYPE, offset)
        struct.pack_into("<I", raw, row + 56, len(payload))
        struct.pack_into("<II", raw, row + 68, 16, 16)
        raw[offset:offset + len(payload)] = payload
    path.write_bytes(raw)
    Path(str(path) + ".gpu_resources").write_bytes(b"")
    Path(str(path) + ".stream").write_bytes(b"")
    if read_patch(path) != resources:
        raise ValueError("patch round-trip mismatch")


ADAPTER = """

-- === HD2ModManager_branch target-discovery retarget (dev candidate B2) ===
-- 真实写入点：目标发现稳定后，释放该 owner 的 r27 物理会话，让 tryAttach
-- 以“新发现的护甲 Unit + 该玩家 avatar 骨架”重新挂载。绝不改写护甲 patch，
-- 也不隐藏/替换其它玩家的 Unit； teammates 的会话保持原样。
local BranchRetarget = (function()
__RETARGET_MODULE__
end)()

local BranchOptions = {}
local BranchBindings = {}
local BranchInstalled = nil

local function state()
    local ok, value = pcall(function() return rawget(_G, '__hd2physbone_runtime') end)
    if ok and type(value) == 'table' then return value end
    return BranchInstalled
end

local function owner_token(avatar)
    if avatar == nil then return '?' end
    local ok, token = pcall(function()
        if type(S) == 'table' and type(S.Unit) == 'table' and type(S.Unit.debug_name) == 'function' then
            return tostring(S.Unit.debug_name(avatar))
        end
    end)
    if ok and type(token) == 'string' then return token end
    return tostring(avatar)
end

local function log(fmt, ...)
    local runtime = state()
    if runtime ~= nil and type(runtime.logger) == 'function' then
        pcall(runtime.logger, fmt, ...)
    end
end

local function apply_binding(avatar, plan, restore)
    local token = plan and plan.avatarToken or owner_token(avatar)
    local runtime = state()
    if runtime == nil then
        -- 离线/未安装运行时：只登记意图，不伪造引擎写入。
        if restore then BranchBindings[token] = nil else BranchBindings[token] = plan end
        return true
    end
    local released, kept = 0, {}
    for _, session in ipairs(runtime.sessions or {}) do
        local sameOwner = avatar ~= nil and session.owner == avatar
            or (plan ~= nil and plan.avatar ~= nil and session.owner == plan.avatar)
        if sameOwner then
            if type(PhysBoneCompat) == 'table' and type(PhysBoneCompat.release) == 'function' then
                pcall(PhysBoneCompat.release, session)
            end
            released = released + 1
        else
            kept[#kept + 1] = session
        end
    end
    runtime.sessions = (#kept > 0) and kept or nil
    runtime.fillPending = true
    runtime.rearmAt = nil
    if restore then BranchBindings[token] = nil else BranchBindings[token] = plan end
    log('[physbone][branch] %s owner=%s unit=%s skeleton=%s 释放旧会话=%d 其余玩家会话=%d；不直接替换护甲 patch',
        restore and '恢复目标' or '目标发现后重绑', token, tostring(plan and plan.unitToken or '?'),
        tostring(plan and plan.avatarToken or '?'), released, #kept)
    return true
end

local function default_bind(avatar, plan)
    return apply_binding(avatar, plan, false)
end
local function default_restore(avatar, plan)
    return apply_binding(avatar, plan, true)
end

local BranchAdapter = {}
function BranchAdapter.new(S, cfg, logger)
    local context = {
        world = function()
            if type(S.Application) == 'table' and type(S.Application.main_world) == 'function' then
                return S.Application.main_world()
            end
            return nil
        end,
        session_key = function() return BranchOptions.sessionKey end,
        route_key = function(avatar) return BranchOptions.routeKey and BranchOptions.routeKey(avatar) or nil end,
        bind_unit = function(avatar, plan)
            local hook = BranchOptions.branchBind or default_bind
            return hook(avatar, plan)
        end,
        restore_unit = function(avatar, plan)
            local hook = BranchOptions.branchRestore or default_restore
            return hook(avatar, plan)
        end,
    }
    return BranchRetarget.new(S, cfg or {}, logger, context)
end
function BranchAdapter.tick(instance, frame)
    return instance:tick('render', (frame or 0) / 60)
end
function BranchAdapter.release(instance)
    return instance:shutdown()
end

local BranchOriginalInstall = PhysBoneRuntime.install
PhysBoneRuntime.install = function(stingray, options)
    BranchOptions = options or {}
    local installed = BranchOriginalInstall(stingray, BranchOptions)
    BranchInstalled = installed
    if BranchOptions.branchRetarget ~= false then
        BranchOptions.attachmentModule = BranchAdapter
        BranchOptions.attachmentProfile = BranchOptions.attachmentProfile or {}
        PhysBoneRuntime.branchRetarget = BranchAdapter.new(stingray, BranchOptions.branchRetargetConfig,
            function(row, critical)
                local runtime = state()
                if runtime ~= nil and type(runtime.logger) == 'function' then
                    pcall(runtime.logger, '[physbone][branch] %s %s', critical and '关键' or '跟踪',
                        tostring(row and row.event or '?'))
                end
            end)
    end
    return installed
end
PhysBoneRuntime.branchBindings = BranchBindings
PhysBoneRuntime.branchAdapter = BranchAdapter

"""

INJECT_ANCHOR = "-- ==== 自动安装 ====\n"


def inject(base: bytes, module: str) -> bytes:
    text = base.decode("utf-8")
    if text.count(INJECT_ANCHOR) != 1:
        raise ValueError("auto-install anchor is not unique")
    if text.count(RETURN_ANCHOR) != 1:
        raise ValueError("physical Lua return anchor is not unique")
    adapter = ADAPTER.replace("__RETARGET_MODULE__", module.rstrip())
    return (text.replace(INJECT_ANCHOR, adapter + INJECT_ANCHOR, 1)).encode("utf-8")


def compile_lua(code: bytes) -> None:
    from lupa.lua51 import LuaRuntime as Lua51
    from lupa.luajit21 import LuaRuntime as LuaJIT
    for vm in (Lua51, LuaJIT):
        compile_fn = vm(encoding=None).eval(b"function(s) assert(loadstring(s)) end")
        compile_fn(code)


def bundle(output: Path, resources: dict[int, bytes], code: bytes, source_patch: bytes) -> dict:
    if output.exists():
        raise FileExistsError(output)
    stage = output / NAME
    stage.mkdir(parents=True)
    write_patch(stage / FILE, resources)
    (stage / "manifest.json").write_text(json.dumps({
        "Version": 1,
        "Guid": str(uuid.uuid5(uuid.NAMESPACE_URL, "hd2modmanager/branch-b2-target-retarget")),
        "Name": NAME,
        "Description": "R27 原版格式物理 + 目标发现后重绑 owner 单元与骨架的开发候选；不改写护甲 patch；未部署、未实机。",
    }, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    zpath = output / (NAME + ".zip")
    with ZipFile(zpath, "w", compression=ZIP_DEFLATED) as zf:
        for item in sorted(stage.iterdir()):
            zf.write(item, f"{NAME}/{item.name}")
    with ZipFile(zpath) as zf:
        if zf.testzip() is not None:
            raise ValueError("zip CRC failure")
        for item in stage.iterdir():
            if zf.read(f"{NAME}/{item.name}") != item.read_bytes():
                raise ValueError(f"zip mismatch: {item.name}")
    (stage / "bundle-verification.json").write_text(json.dumps({
        "sourcePatchSha256": sha(source_patch),
        "physicalLuaSha256": sha(code),
        "physicalLuaBytes": len(code),
        "maxLuaResourceBytes": max(len(v) + 8 for v in resources.values()),
        "maxAllowedBytes": LIMIT,
        "zipSha256": sha(zpath.read_bytes()),
        "verified": ["Lua 5.1 compile", "LuaJIT 2.1 compile", "8 Lua entries", "ZIP CRC", "round-trip patch"],
        "unchangedResources": {f"{k:016x}": sha(v) for k, v in resources.items() if k != PHYSICAL},
        "gameTested": False,
        "deployed": False,
        "builtUtc": datetime.now(timezone.utc).isoformat(),
    }, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return {
        "output": str(output),
        "zip": str(zpath),
        "zipSha256": sha(zpath.read_bytes()),
        "physicalLuaBytes": len(code),
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT / "outputs" / "branch-r27-b2-20261201")
    args = parser.parse_args()
    if not PATCH.is_file():
        raise FileNotFoundError(PATCH)
    source_patch = PATCH.read_bytes()
    resources = read_patch(PATCH)
    module = (ROOT / "src" / "armor_target_retarget.lua").read_text(encoding="utf-8")
    code = inject(resources[PHYSICAL], module)
    compile_lua(code)
    if len(code) + 8 > LIMIT:
        raise ValueError("physical Lua exceeds Chef 4 MiB limit")
    resources[PHYSICAL] = code
    receipt = bundle(args.output, resources, code, source_patch)
    (args.output / "source").mkdir(exist_ok=True)
    (args.output / "source" / "physical-r27-with-retarget.lua").write_bytes(code)
    (args.output / "build-receipt.json").write_text(json.dumps(receipt, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(receipt, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
