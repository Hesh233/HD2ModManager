"""把单骨架动画配套（test11 等）幂等同步进 R17 Chef 交付包的三个 Lua 资源。

背景：
  R17 交付 Mod 的 `9ba626afa44a3aa3.patch_0` 内含三个 Chef addon（physical/vrd/avatar）。
  avatar 资源内嵌 `local cfg=(function()return {...})()`，其中 profiles/layouts/profileSummary/
  machineIds 决定自动骨架路由；physical 资源内嵌 R7Layouts 与 r15_embedded_carriers，
  决定 certified single-skeleton rig 的绑定。此前客户端只写随包 skeleton-lua 模板，
  没有回写这个交付 Mod，导致 test11 打包完成后，R17 交付包里既没有 test11 的
  avatar profile/layouts，也没有对应的物理 layout 与 spring/driver rig。

本模块只做离线幂等回写：
  * 不重烘动画、不改 test11 的 patch；
  * 不改游戏 data 目录；
  * 只改用户受管库中的 R17 交付 Mod patch；
  * 重复执行不追加重复条目，patch 字节保持不变；
  * 原 patch 写入隐藏备份目录 `.primary-backup/`，只备份第一次修改前的版本。
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import json
import os
import stat
import struct
from pathlib import Path

from .archive import TocArchive
from .primary_skeleton import (
    CHEF_LUA_LIMIT, CHEF_LUA_PREFIX_BYTES,
    _find_table_end, _fit_physics_lua,
    _layout_entries, _sync_layout_table,
    _lua_value,
    _read_json,
    _sha,
)

LUA_TYPE = 0xA14E8DFA2CD117E2
PATCH_NAME = "9ba626afa44a3aa3.patch_0"
BACKUP_DIR = ".primary-backup"
MARKER = "r17-delivery-sync.json"

PHYSICAL_MODULE = "mods/hd2modmanager/physbone"
VRD_MODULE = "mods/hd2modmanager/physbone_vrd_r17"
AVATAR_MODULE = "mods/hd2modmanager/armor_animation_route_r17"
VERSION = "2.3.21-test.r17-vrd-perf"
AVATAR_VERSION = "1.7.1-test.r17-vrd-perf"


def _write_bytes_preserving_mode(path: Path, data: bytes) -> None:
    """Atomically replace a managed-library file without mutating hard-link peers."""
    original = path.stat().st_mode if path.exists() else None
    temp = path.with_name(path.name + ".hd2tmp-" + os.urandom(8).hex())
    try:
        temp.write_bytes(data)
        if original is not None:
            os.chmod(temp, original)
        if path.exists() and original is not None and not original & stat.S_IWRITE:
            os.chmod(path, original | stat.S_IWRITE)
        os.replace(temp, path)
        if original is not None:
            os.chmod(path, original)
    finally:
        if temp.exists():
            temp.unlink()


def _write_json(path: Path, value) -> None:
    _write_bytes_preserving_mode(
        path, json.dumps(value, ensure_ascii=False, indent=2).encode("utf-8"))


def _lua_payloads(patch: Path) -> tuple[list[tuple[int, int, object]], dict[str, tuple[object, str]]]:
    raw = patch.read_bytes()
    archive = TocArchive.parse_parts(raw)
    if len(archive.entries) != 3:
        raise ValueError("R17 patch 必须恰好包含 3 个 Lua 资源")
    entries = list(archive.entries.values())
    modules: dict[str, tuple[object, str]] = {}
    for entry in entries:
        payload = bytes(entry.toc_data)
        if len(payload) < 8:
            raise ValueError("Lua 资源负载缺少 Chef 版本前缀")
        code_length, version = struct.unpack_from("<II", payload, 0)
        if version != 2 or len(payload) != code_length + 8:
            raise ValueError("Lua 资源负载长度/版本不一致")
        code = payload[8:]
        first = code.splitlines()[0].decode("utf-8", "replace") if code.splitlines() else ""
        prefix = "-- HD2-Addon: "
        if not first.startswith(prefix):
            raise ValueError("Lua 资源缺少 HD2-Addon 头")
        module = first[len(prefix):].strip()
        if module not in (PHYSICAL_MODULE, VRD_MODULE, AVATAR_MODULE):
            raise ValueError("patch 内含非 R17 Chef 资源：" + module)
        if module in modules:
            raise ValueError("patch 内 Lua 资源重复：" + module)
        modules[module] = (entry, code.decode("utf-8"))
    if set(modules) != {PHYSICAL_MODULE, VRD_MODULE, AVATAR_MODULE}:
        raise ValueError("R17 三资源不完整（physical/vrd/avatar）")
    if VERSION not in modules[PHYSICAL_MODULE][1] or VERSION not in modules[VRD_MODULE][1]:
        raise ValueError("目标 patch 不是 r17-vrd-perf 版本")
    if AVATAR_VERSION not in modules[AVATAR_MODULE][1]:
        raise ValueError("avatar 资源不是 r17-vrd-perf 版本")
    return entries, modules


def _write_lua_patch(patch: Path, entries: list[object], modules: dict[str, tuple[object, str]]) -> str:
    """Rewrite the 3-resource bundle, preserving order, IDs and Chef payload framing."""
    payloads: list[bytes] = []
    for entry in entries:
        first = bytes(entry.toc_data[8:]).splitlines()[0].decode("utf-8", "replace")
        module = first[len("-- HD2-Addon: "):].strip()
        code = modules[module][1].encode("utf-8")
        if len(code) + CHEF_LUA_PREFIX_BYTES > CHEF_LUA_LIMIT:
            raise ValueError(f"{module} Lua 超过 Chef 4 MiB 限额")
        payloads.append(struct.pack("<II", len(code), 2) + code)

    count = len(entries)
    cursor = (104 + count * 80 + 15) & ~15
    offsets: list[int] = []
    for payload in payloads:
        offsets.append(cursor)
        cursor += len(payload)
    total = (cursor + 15) & ~15
    raw = bytearray(total)
    struct.pack_into("<III", raw, 0, 0xF0000011, 1, count)
    struct.pack_into("<Q", raw, 32, total)
    struct.pack_into("<QQII", raw, 80, LUA_TYPE, count, 16, 16)
    for index, (entry, payload, offset) in enumerate(zip(entries, payloads, offsets)):
        at = 104 + index * 80
        struct.pack_into(
            "<QQQQQQQIIIIII",
            raw,
            at,
            entry.file_id,
            entry.type_id,
            offset,
            0,  # R17 Lua resources are fully inline; no stream/GPU payload
            0,
            entry.unknown1,
            entry.unknown2,
            len(payload),
            len(entry.stream_data),
            len(entry.gpu_data),
            entry.unknown3,
            entry.unknown4,
            index + 1,
        )
        raw[offset:offset + len(payload)] = payload

    parsed = TocArchive.parse_parts(raw)
    if len(parsed.entries) != count:
        raise ValueError("回写后 patch 资源数不一致")
    for entry in entries:
        first = bytes(entry.toc_data[8:]).splitlines()[0].decode("utf-8", "replace")
        module = first[len("-- HD2-Addon: "):].strip()
        expected = modules[module][1].encode("utf-8")
        check = parsed.get_entry(entry.file_id, entry.type_id)
        if check is None or bytes(check.toc_data[8:]) != expected:
            raise ValueError("回写后 Lua 资源字节校验失败：" + module)

    backup = patch.parent / BACKUP_DIR / PATCH_NAME
    backup.parent.mkdir(parents=True, exist_ok=True)
    if not backup.exists():
        backup.write_bytes(patch.read_bytes())
    _write_bytes_preserving_mode(patch, bytes(raw))
    for suffix in (".gpu_resources", ".stream"):
        companion = Path(str(patch) + suffix)
        if not companion.exists():
            companion.write_bytes(b"")
    return _sha(bytes(raw))


def _lua_value_end(text: str, start: int) -> int:
    """Return the end of one generated Lua value, excluding trailing whitespace."""
    while start < len(text) and text[start].isspace():
        start += 1
    if start >= len(text):
        raise ValueError("avatar Lua 表项缺少值")
    if text[start] == "{":
        return _find_table_end(text, start) + 1
    if text[start] == '"':
        index = start + 1
        escaped = False
        while index < len(text):
            char = text[index]
            if escaped:
                escaped = False
            elif char == "\\":
                escaped = True
            elif char == '"':
                return index + 1
            index += 1
        raise ValueError("avatar Lua 表项字符串未闭合")
    end = start
    while end < len(text) and text[end] not in ",}":
        end += 1
    while end > start and text[end - 1].isspace():
        end -= 1
    return end


def _inject_table_field(text: str, field: str, additions: dict[str, object], owner: str | None = None) -> tuple[str, int]:
    anchor = field + "={"
    if text.count(anchor) != 1:
        raise ValueError("avatar Lua 缺少唯一锚点：" + field)
    at = text.index(anchor)
    brace = at + len(field) + 1
    end = _find_table_end(text, brace)
    table = text[brace:end + 1]
    if owner:
        rendered, count = _sync_layout_table(table, additions, owner, preserve_foreign=False)
        return text[:brace] + rendered + text[end + 1:], count
    changed = 0
    for key, value in additions.items():
        needle = f'["{key}"]='
        existing = table.find(needle)
        rendered = _lua_value(value)
        if existing < 0:
            separator = "" if not table[1:-1].strip() else ","
            table = table[:-1] + separator + needle + rendered + "}"
            changed += 1
            continue
        value_start = existing + len(needle)
        while value_start < len(table) and table[value_start].isspace():
            value_start += 1
        value_end = _lua_value_end(table, value_start)
        if table[value_start:value_end] == rendered:
            continue
        table = table[:value_start] + rendered + table[value_end:]
        changed += 1
    if not changed:
        return text, 0
    return text[:brace] + table + text[end + 1:], changed


def _resolve_model_directory(animation_dir: Path, meta: dict) -> Path:
    """Resolve the real single-skeleton model by its bind marker.

    Physics rigs are optional source data.  A Patch ZIP may legitimately contain
    neither spring nor driver rig; that must not prevent avatar/profile delivery
    synchronization or cause the client to invent empty rigs.
    """
    candidates: list[Path] = []
    route = meta.get("routeModelDirectory")
    if isinstance(route, str) and route.strip():
        candidates.append(Path(route))
    parent = animation_dir.parent
    candidates.extend(sorted(parent.iterdir()) if parent.is_dir() else [])
    bind = meta.get("bindSha256")
    seen: set[Path] = set()
    for candidate in candidates:
        if not candidate.is_dir():
            continue
        resolved = candidate.resolve()
        if resolved in seen:
            continue
        seen.add(resolved)
        marker = resolved / "sectional" / "single-skeleton.json"
        if not marker.is_file():
            continue
        if bind is None or _read_json(marker).get("bindSha256") == bind:
            return resolved
    raise ValueError("找不到 bind 匹配的单骨架模型目录")


def _companion_data(animation_dir: Path) -> dict:
    meta = _read_json(animation_dir / "independent-animation.json")
    route = _read_json(animation_dir / "animation-route-profile.json")
    profile_id = meta.get("registeredProfileId") or (
        route.get("profileSummary") or [{}]
    )[0].get("id")
    if not isinstance(profile_id, str) or len(profile_id) != 32:
        raise ValueError("动画配套缺少合法 registeredProfileId")
    profile = dict((route.get("profiles") or {}).get(profile_id) or {})
    if not profile.get("machineId") or not profile.get("animationIdsHex"):
        raise ValueError("animation-route-profile.json 缺少 profile 路由数据")
    summary = next((s for s in route.get("profileSummary") or [] if s.get("id") == profile_id), {})
    single_path = animation_dir / "single-skeleton.json"
    single = _read_json(single_path) if single_path.is_file() else {}
    torso = next((s for rid, s in (route.get("layouts") or {}).items()
                  if s.get("role") == "Torso" and s.get("count")), {})
    profile.update({
        "modelScale": single.get("modelScale", profile.get("modelScale", 1)),
        "modelNodes": profile.get("modelNodes", torso.get("count")),
        "bindSha256": summary.get("bindSha256") or single.get("bindSha256") or profile.get("bindSha256"),
        "effectiveConfigSha256": summary.get("effectiveConfigSha256")
        or single.get("configSha256") or profile.get("effectiveConfigSha256"),
    })
    profile = {k: v for k, v in profile.items() if v is not None}
    summary_entry = {k: profile[k] for k in (
        "machine", "machineId", "modelScale", "modelNodes", "bindSha256", "effectiveConfigSha256"
    ) if k in profile}
    layouts = {str(k).lower(): v for k, v in (route.get("layouts") or {}).items()
               if str(k).lower() != "4d1c334d294dfa97"}
    model_dir = _resolve_model_directory(animation_dir, meta)
    spring_path = model_dir / "sectional" / "physbone-rig.bin"
    driver_path = model_dir / "sectional" / "physbone-driver-rig.bin"
    if spring_path.is_file() != driver_path.is_file():
        raise ValueError("单骨架模型物理 rig 不完整：spring/driver 必须同时存在或同时缺失")
    has_physics_rig = spring_path.is_file() and driver_path.is_file()
    spring = spring_path.read_bytes() if has_physics_rig else None
    driver = driver_path.read_bytes() if has_physics_rig else None
    if has_physics_rig and (not spring.startswith(b"HD2SRG01") or not driver.startswith(b"HD2DRV01")):
        raise ValueError("单骨架模型物理 rig 文件头无效")
    source_hashes = {
        "independentAnimation": _sha((animation_dir / "independent-animation.json").read_bytes()),
        "animationRouteProfile": _sha((animation_dir / "animation-route-profile.json").read_bytes()),
    }
    if has_physics_rig:
        source_hashes.update(springRig=_sha(spring), driverRig=_sha(driver))
    return dict(
        profileId=profile_id,
        profile=profile,
        profileSummary=summary_entry,
        layouts=layouts,
        machineIds={profile["machine"]: profile["machineId"]},
        hasPhysicsRig=has_physics_rig,
        spring=base64.b64encode(spring).decode("ascii") if spring is not None else None,
        driver=base64.b64encode(driver).decode("ascii") if driver is not None else None,
        sourceSha256=source_hashes,
        modelDirectory=str(model_dir),
    )


def _sync_avatar(text: str, data: dict) -> tuple[str, dict[str, int]]:
    pid = data["profileId"]
    changes: dict[str, int] = {}
    for field, additions in (
        ("[\"profiles\"]", {pid: data["profile"]}),
        ("[\"layouts\"]", data["layouts"]),
        ("[\"profileSummary\"]", {pid: data["profileSummary"]}),
        ("[\"machineIds\"]", data["machineIds"]),
    ):
        text, count = _inject_table_field(text, field, additions, owner=pid if field == '["layouts"]' and data.get('replaceLayouts') else None)
        if count:
            changes[field.strip('[]"')] = count
    return text, changes


def _sync_physical(text: str, data: dict, animation_dir: Path) -> tuple[str, dict[str, int]]:
    changes: dict[str, int] = {}
    entries = _layout_entries(animation_dir, data["profileId"])
    if not entries:
        raise ValueError("动画配套没有可追加的物理 layout 配置")
    anchor = "local R7Layouts={"
    if text.count(anchor) != 1:
        raise ValueError("physical Lua 缺少唯一 R7Layouts 锚点")
    at = text.index(anchor)
    brace = at + len(anchor) - 1
    end = _find_table_end(text, brace)
    table = text[brace:end + 1]
    synced, count = _sync_layout_table(table, entries, data["profileId"] if data.get("replaceLayouts") else None)
    if count:
        text = text[:brace] + synced + text[end + 1:]
        changes["R7Layouts"] = count

    start = text.find("local function r15_embedded_carriers(Compat)")
    if start < 0:
        raise ValueError("physical Lua 缺少 r15_embedded_carriers 工厂")
    end_marker = " return out\nend\n"
    end = text.find(end_marker, start)
    if end < 0:
        raise ValueError("physical Lua 的 r15_embedded_carriers 工厂缺少结束锚点")
    body = text[start:end]
    if _lua_value(data["profileId"]) + ")" not in body:
        row = (" add(" + _lua_value(data["spring"]) + "," + _lua_value(data["driver"])
               + "," + _lua_value(data["profileId"]) + ") -- " + data["profileId"] + "\n")
        text = text[:end] + row + text[end:]
        changes["embeddedCarrier"] = 1
    return text, changes


def sync_r17_delivery(target_patch: Path, animation_dir: Path, apply: bool = False, *, replace_layouts: bool = False) -> dict:
    """幂等回写 R17 交付包；默认预演，apply=True 才写盘。"""
    target_patch = Path(target_patch).resolve()
    animation_dir = Path(animation_dir).resolve()
    if target_patch.name != PATCH_NAME or not target_patch.is_file():
        raise ValueError("目标必须是已存在的 R17 交付包 " + PATCH_NAME)
    entries, modules = _lua_payloads(target_patch)
    data = _companion_data(animation_dir)
    data["replaceLayouts"] = replace_layouts

    avatar, avatar_changes = _sync_avatar(modules[AVATAR_MODULE][1], data)
    physical_changes: dict[str, int] = {}
    physics_skipped = None if data["hasPhysicsRig"] else "source-model-has-no-physics-rig"
    compacted = False
    if data["hasPhysicsRig"]:
        physical, physical_changes = _sync_physical(modules[PHYSICAL_MODULE][1], data, animation_dir)
        payload, compacted = _fit_physics_lua(physical, "R17 交付包物理 Lua")
        if compacted:
            physical = payload.decode("utf-8")
            if not physical_changes:  # Repair a legacy oversized resource even on a layout no-op.
                physical_changes["sizeRepair"] = 1
    changes = {"avatar": avatar_changes, "physical": physical_changes}
    total = sum(sum(part.values()) for part in changes.values())
    result: dict = dict(
        changed=total > 0,
        changeCount=total,
        compactedPhysical=compacted if data["hasPhysicsRig"] else False,
        changes=changes,
        profileId=data["profileId"],
        targetPatch=str(target_patch),
        source=data["sourceSha256"],
        modelDirectory=data["modelDirectory"],
        hasPhysicsRig=data["hasPhysicsRig"],
    )
    if physics_skipped:
        result["physicsSkipped"] = physics_skipped
    if not total:
        result["reason"] = "all-present"
        return result
    if not apply:
        result["dryRun"] = True
        return result

    modules[AVATAR_MODULE] = (modules[AVATAR_MODULE][0], avatar)
    if data["hasPhysicsRig"]:
        modules[PHYSICAL_MODULE] = (modules[PHYSICAL_MODULE][0], physical)
    result["targetSha256"] = _write_lua_patch(target_patch, entries, modules)
    _write_json(target_patch.parent / MARKER, dict(
        contract="hd2-r17-delivery-sync-v1",
        profileId=data["profileId"],
        source=data["sourceSha256"],
        modelDirectory=data["modelDirectory"],
        changes=changes,
        compactedPhysical=compacted if data["hasPhysicsRig"] else False,
        hasPhysicsRig=data["hasPhysicsRig"],
        physicsSkipped=physics_skipped,
        patchSha256=result["targetSha256"],
        backupFile=f"{BACKUP_DIR}/{PATCH_NAME}",
    ))
    result["apply"] = True
    result["marker"] = MARKER
    return result


def main(argv: list[str] | None = None) -> int:
    # main.py 已按 `sync-r17` 分派到这里，因此这里只解析该子命令自己的参数。
    parser = argparse.ArgumentParser(description="同步 test11 avatar/物理配置到 R17 交付 patch")
    parser.add_argument("--animation-dir", type=Path, required=True)
    parser.add_argument("--target-patch", type=Path, required=True)
    parser.add_argument("--apply", action="store_true")
    parser.add_argument("--replace-layouts", action="store_true")
    args = parser.parse_args(argv)
    try:
        result = sync_r17_delivery(args.target_patch, args.animation_dir, args.apply, replace_layouts=args.replace_layouts)
    except Exception as error:  # noqa: BLE001 - CLI 边界统一转 JSON 错误
        print(json.dumps(dict(status="ERROR", error=str(error)), ensure_ascii=False))
        return 2
    print(json.dumps(dict(status="OK", **result), ensure_ascii=False))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
