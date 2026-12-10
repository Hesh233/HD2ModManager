"""R18 单骨架动画配套 -> R18 Chef 交付包配置资源同步（离线、幂等）。

R18 的 `9ba626afa44a3aa3.patch_0` 内含 3 个 Chef addon + 5 个无 addon 头的
LUA 配置资源（avatar/physics/rules/legacy/catalog）。求解代码不再内嵌
profile/layout/carrier 字面量，因此客户端打包单骨架动画后必须回写配置资源：

  * avatar：P 行（profile）、M 行（machine -> machineId）、L 行（布局）、
    原生骨架通配行（L|4d1c334d294dfa97|...|*|...，任意节点数，锚点留 0 由
    运行期按实际观察值解析）；运行期不支持通配的旧包保留按节点数变体；
  * physics：L 行（独立模型 layout + driverContractKey）、C 行（spring/driver rig）。

动画采样 ID 始终使用独立命名空间（v2 主骨架语义）：
  official / independent -> hash64('<namespace>/animations/<id>')

`official` 只表示选中主路由 profile，不再覆盖官方动画 ID。若发现旧 v1/official
全局覆盖，`--apply` 会先调用 primary-id 做无损 ID 迁移（3180 个负载逐行 SHA
不变），再同步配置；预演只报告迁移需求，不写盘。

只改受管库里的 R18 交付 patch；不重烘、不改游戏 data。重复执行字节不变；
第一次修改前备份到 `.primary-backup/`。
"""
from __future__ import annotations

import argparse
import hashlib
import json
import struct
from pathlib import Path

from .archive import TocArchive
from .independent_animation import hash64
from .primary_skeleton import EXPECTED_COUNT, _patch_state, _read_json, _sha, primary_id
from .r17_delivery_sync import (
    BACKUP_DIR,
    PATCH_NAME,
    _companion_data,
    _write_bytes_preserving_mode,
)

LUA_TYPE = 0xA14E8DFA2CD117E2
CHEF_LIMIT = 4 * 1024 * 1024
MARKER = "r18-delivery-sync.json"
NATIVE_RID = "4d1c334d294dfa97"
DEFAULT_ANIM_ARCHIVE = "18235e0c9ec0e636"

HEADERS = {
    "avatar": "-- HD2-R18-Config: avatar v1",
    "physics": "-- HD2-R18-Config: physics v1",
    "rules": "-- HD2-R18-Config: rules v1",
    "legacy": "-- HD2-R18-Config: legacy v1",
    "catalog": "-- HD2-R18-Config: catalog v1",
}
ADDON_MODULES = (
    "mods/hd2modmanager/physbone",
    "mods/hd2modmanager/physbone_vrd_r18",
    "mods/hd2modmanager/armor_animation_route_r18",
)


def _samples(values: list[str], count: int = 16) -> list[str]:
    if not values:
        return []
    if len(values) <= count:
        return values[:]
    picked: list[str] = []
    used: set[int] = set()
    for index in range(count):
        at = round(index * (len(values) - 1) / (count - 1))
        if at not in used:
            used.add(at)
            picked.append(values[at])
    return picked


def _animation_samples(animation_dir: Path, profile_id: str) -> tuple[list[str], int, str, str]:
    """Return independent-ID samples for either primary-selection mode."""
    report_path = animation_dir / "build-report.json"
    ids: list[str] = []
    ids_are_independent = False
    if report_path.is_file():
        report = _read_json(report_path)
        rows = report.get("animations")
        if isinstance(rows, list) and rows:
            ids = [str(row["id"]).lower() for row in rows]
    if not ids:
        route = _read_json(animation_dir / "animation-route-profile.json")
        blob = str(((route.get("profiles") or {}).get(profile_id) or {}).get("animationIdsHex") or "")
        ids = [blob[i:i + 16] for i in range(0, len(blob) - 15, 16)]
        ids_are_independent = True
        if not ids:
            raise ValueError("动画配套没有可用的动画 ID（build-report 与 animationIdsHex 均为空）")

    primary_path = animation_dir / "primary-skeleton.json"
    primary = _read_json(primary_path) if primary_path.is_file() else {}
    mode = primary.get("mode") or "independent"
    meta = _read_json(animation_dir / "independent-animation.json")
    namespace = meta.get("namespace") or ""
    if not namespace:
        raise ValueError("独立模式缺少 independent-animation.json namespace")
    values = ids if ids_are_independent else [
        f"{hash64(f'{namespace}/animations/{value}'):016x}" for value in ids
    ]
    archive = str(primary.get("animationPatch") or meta.get("extraSkeletonPatch") or "")
    archive = archive.split(".")[0] or DEFAULT_ANIM_ARCHIVE
    return _samples(values), len(ids), archive, mode


def _upsert(rows: list[str], key: str, row: str) -> int:
    for index, existing in enumerate(rows):
        if existing.startswith(key):
            if existing == row:
                return 0
            rows[index] = row
            return 1
    rows.append(row)
    return 1


def _anchor_text(spec: dict) -> str:
    parts = []
    for node in spec.get("nodes") or []:
        index = node.get("index")
        index = int(index) if isinstance(index, int) and index >= 0 else 0
        parts.append(f"{node['name']}:{index}")
    return ",".join(parts)


def _avatar_row(rid: str, spec: dict) -> str:
    count = "*" if spec.get("anyCount") else str(int(spec.get("count") or 0))
    return "|".join([
        "L", rid, str(spec.get("kind") or ""), str(spec.get("role") or ""),
        str(spec.get("profile") or ""), count,
        str(spec.get("unitPayloadSha256") or ""), _anchor_text(spec),
    ])


def _physics_row(rid: str, spec: dict) -> str:
    return "|".join([
        "L", rid, str(spec.get("kind") or ""), str(spec.get("profile") or ""),
        str(int(spec.get("count") or 0)), str(spec.get("driverContractKey") or ""),
        str(spec.get("unitPayloadSha256") or ""),
    ])


def _native_variants(lines: list[str], counts: set[int]) -> list[str]:
    base = next((line for line in lines if line.startswith(f"L|{NATIVE_RID}|")), None)
    if base is None:
        return []
    fields = base.split("|")
    if len(fields) < 8:
        return []
    sha = fields[6]
    anchors = ",".join(f"{item.split(':')[0]}:0" for item in fields[7].split(",") if item)
    rows = []
    for count in sorted(counts):
        rows.append(f"L|{NATIVE_RID}:{count}|native_avatar|native||{count}|{sha}|{anchors}")
    return rows


def _native_wildcard(lines: list[str], spec: dict | None) -> tuple[str, list[str]]:
    """Return (wildcard row, stale fixed-count variant rows).

    The native avatar is routed by whatever scene-graph count the game reports,
    so the config keeps exactly one '*' row with lazy anchors; any per-count
    variant rows from an earlier build are removed.
    """
    base = next((line for line in lines if line.startswith(f"L|{NATIVE_RID}|")), None)
    sha = ""
    anchors = ""
    if base:
        fields = base.split("|")
        if len(fields) >= 8:
            sha = fields[6]
            anchors = ",".join(f"{item.split(':')[0]}:0" for item in fields[7].split(",") if item)
    if not sha and spec:
        sha = str(spec.get("unitPayloadSha256") or "")
    if not anchors and spec:
        anchors = ",".join(f"{node.get('name')}:0" for node in (spec.get("nodes") or []))
    stale = [line for line in lines if line.startswith(f"L|{NATIVE_RID}:")]
    return f"L|{NATIVE_RID}|native_avatar|native||*|{sha}|{anchors}", stale


def _remove_obsolete_layouts(rows: list[str], data: dict, profile_column: int) -> int:
    if not data.get("replaceLayouts"):
        return 0
    fresh = data["layouts"] or {}
    owner = data["profileId"]
    stale = []
    for row in rows:
        fields = row.split("|", profile_column + 1)
        if (len(fields) > profile_column and fields[0] == "L" and fields[2] == "independent_model"
                and fields[profile_column] == owner and fields[1] not in fresh):
            stale.append(row)
    for row in stale:
        rows.remove(row)
    return len(stale)


def sync_avatar(text: str, data: dict, samples: list[str], animation_count: int,
                anim_archive: str, native_any_count: bool = True,
                primary_profile: str | None = None) -> tuple[str, dict[str, int]]:
    lines = text.splitlines()
    if not lines or lines[0] != HEADERS["avatar"]:
        raise ValueError("avatar 配置资源头不符")
    pid = data["profileId"]
    profile = data["profile"]
    torso = next((spec for spec in (data["layouts"] or {}).values() if spec.get("role") == "Torso"), {})
    nodes = profile.get("modelNodes") or torso.get("count") or 0
    scale = float(profile.get("modelScale") or 1)
    row = "|".join([
        "P", pid, str(profile["machine"]), str(profile["machineId"]), str(animation_count),
        ",".join(samples), str(profile.get("bindSha256") or ""),
        str(profile.get("effectiveConfigSha256") or ""), str(nodes),
        "%g" % scale, anim_archive,
    ])
    body = lines[1:]
    changes: dict[str, int] = {}
    primary_key = "S|primaryProfile|"
    current_primary = next((line[len(primary_key):] for line in body if line.startswith(primary_key)), "")
    if primary_profile:
        changes["primaryProfile"] = _upsert(body, primary_key, primary_key + primary_profile)
    elif current_primary == pid:
        body.remove(primary_key + pid)
        changes["primaryProfile"] = 1
    changes["profiles"] = _upsert(body, f"P|{pid}|", row)
    changes["machineIds"] = _upsert(body, f"M|{profile['machine']}|",
                                     f"M|{profile['machine']}|{profile['machineId']}")
    layouts = _remove_obsolete_layouts(body, data, profile_column=4)
    for rid, spec in sorted((data["layouts"] or {}).items()):
        # The native avatar row is owned by the wildcard branch below.
        if native_any_count and rid == NATIVE_RID:
            continue
        layouts += _upsert(body, f"L|{rid}|", _avatar_row(rid, spec))
    if layouts:
        changes["layouts"] = layouts
    if native_any_count:
        native_spec = next((spec for rid, spec in (data["layouts"] or {}).items()
                            if rid == NATIVE_RID), None)
        row, stale = _native_wildcard(body, native_spec)
        native_changes = _upsert(body, f"L|{NATIVE_RID}|", row)
        for variant in stale:
            body.remove(variant)
            native_changes += 1
        if native_changes:
            changes["nativeWildcard"] = native_changes
    else:
        variants = 0
        if nodes:
            for variant in _native_variants(body, {int(nodes)}):
                key = variant.split("|")[1] + "|"
                variants += _upsert(body, f"L|{key}", variant)
        if variants:
            changes["nativeVariants"] = variants
    return "\n".join([lines[0], *body]) + "\n", {k: v for k, v in changes.items() if v}


def sync_physics(text: str, data: dict) -> tuple[str, dict[str, int]]:
    lines = text.splitlines()
    if not lines or lines[0] != HEADERS["physics"]:
        raise ValueError("physics 配置资源头不符")
    body = lines[1:]
    changes: dict[str, int] = {}
    layouts = _remove_obsolete_layouts(body, data, profile_column=3)
    for rid, spec in sorted((data["layouts"] or {}).items()):
        layouts += _upsert(body, f"L|{rid}|", _physics_row(rid, spec))
    if layouts:
        changes["layouts"] = layouts
    carrier = f"C|{data['profileId']}|{data['spring']}|{data['driver']}"
    changes["carrier"] = _upsert(body, f"C|{data['profileId']}|", carrier)
    return "\n".join([lines[0], *body]) + "\n", {k: v for k, v in changes.items() if v}


def _read_patch(patch: Path) -> tuple[TocArchive, list[object], dict[str, str]]:
    archive = TocArchive.parse_parts(patch.read_bytes())
    if len(archive.entries) != 8:
        raise ValueError("R18 patch 必须恰好包含 8 个 Lua 资源（3 addon + 5 配置）")
    modules: dict[str, str] = {}
    for entry in archive.entries.values():
        payload = bytes(entry.toc_data)
        if len(payload) < 8:
            raise ValueError("Lua 资源负载缺少 Chef 版本前缀")
        length, version = struct.unpack_from("<II", payload, 0)
        if version != 2 or len(payload) != length + 8:
            raise ValueError("Lua 资源负载长度/版本不一致")
        code = payload[8:]
        first = code.splitlines()[0].decode("utf-8", "replace") if code.splitlines() else ""
        if first.startswith("-- HD2-Addon: "):
            module = first[len("-- HD2-Addon: "):].strip()
            if module not in ADDON_MODULES:
                raise ValueError("patch 内含非 R18 addon：" + module)
        else:
            name = next((key for key, header in HEADERS.items() if first == header), None)
            if name is None:
                raise ValueError("patch 内含未知配置资源：" + first[:64])
            module = "config:" + name
        if module in modules:
            raise ValueError("patch 内 Lua 资源重复：" + module)
        modules[module] = code.decode("utf-8")
    expected = {"config:" + name for name in HEADERS} | set(ADDON_MODULES)
    if set(modules) != expected:
        raise ValueError("R18 资源不完整：" + ", ".join(sorted(expected - set(modules))))
    return archive, list(archive.entries.values()), modules


def _write_patch(patch: Path, entries: list[object], modules: dict[str, str], addon_bytes: dict[str, bytes]) -> str:
    payloads: list[bytes] = []
    expected: list[bytes] = []
    for entry in entries:
        code = bytes(entry.toc_data[8:])
        first = code.splitlines()[0].decode("utf-8", "replace")
        if first.startswith("-- HD2-Addon: "):
            module = first[len("-- HD2-Addon: "):].strip()
            code = addon_bytes[module]
        else:
            name = next(key for key, header in HEADERS.items() if first == header)
            code = modules["config:" + name].encode("utf-8")
            if len(code) + 8 > CHEF_LIMIT:
                raise ValueError(f"{name} 配置超过 Chef 4 MiB 限额")
        expected.append(code)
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
            "<QQQQQQQIIIIII", raw, at,
            entry.file_id, entry.type_id, offset,
            0, 0,
            entry.unknown1, entry.unknown2,
            len(payload), len(entry.stream_data), len(entry.gpu_data),
            entry.unknown3, entry.unknown4, index + 1,
        )
        raw[offset:offset + len(payload)] = payload

    parsed = TocArchive.parse_parts(raw)
    if len(parsed.entries) != count:
        raise ValueError("回写后 patch 资源数不一致")
    for entry, code in zip(entries, expected):
        check = parsed.get_entry(entry.file_id, entry.type_id)
        if check is None or bytes(check.toc_data[8:]) != code:
            raise ValueError("回写后 Lua 资源字节校验失败：" + str(entry.file_id))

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


def sync_r18_delivery(target_patch: Path, animation_dir: Path, apply: bool = False, *, replace_layouts: bool = False) -> dict:
    """幂等回写 R18 交付包配置资源；默认预演，apply=True 才写盘。"""
    target_patch = Path(target_patch).resolve()
    animation_dir = Path(animation_dir).resolve()
    if target_patch.name != PATCH_NAME or not target_patch.is_file():
        raise ValueError("目标必须是已存在的 R18 交付包 " + PATCH_NAME)
    archive, entries, modules = _read_patch(target_patch)
    data = _companion_data(animation_dir)
    data["replaceLayouts"] = replace_layouts
    primary_state = _patch_state(animation_dir)
    migration = None
    if primary_state["idMode"] == "official":
        migration = (primary_id(animation_dir, primary_state["mode"], True) if apply else
                     dict(wouldChange=True, fromIdMode="official", toIdMode="independent",
                          globalAnimationOverride=False, idChanges=EXPECTED_COUNT))
    samples, animation_count, anim_archive, mode = _animation_samples(animation_dir, data["profileId"])

    avatar, avatar_changes = sync_avatar(modules["config:avatar"], data, samples, animation_count,
                                         anim_archive, native_any_count="anyCount" in modules[ADDON_MODULES[2]],
                                         primary_profile=data["profileId"] if mode == "official" else None)
    physics_changes: dict[str, int] = {}
    physics_skipped = None if data["hasPhysicsRig"] else "source-model-has-no-physics-rig"
    if data["hasPhysicsRig"]:
        physics, physics_changes = sync_physics(modules["config:physics"], data)
    changes = {"avatar": avatar_changes, "physics": physics_changes}
    total = sum(sum(part.values()) for part in changes.values())
    migration_applied = bool(migration and migration.get("apply"))
    addon_bytes = {module: modules[module].encode("utf-8") for module in ADDON_MODULES}
    result: dict = dict(
        changed=total > 0 or migration_applied or bool(migration),
        changeCount=total + (1 if migration else 0),
        changes=changes,
        profileId=data["profileId"],
        mode=mode,
        primaryProfile=data["profileId"] if mode == "official" else None,
        idMode="independent",
        globalAnimationOverride=False,
        animationCount=animation_count,
        sampleCount=len(samples),
        animArchive=anim_archive,
        targetPatch=str(target_patch),
        source=data["sourceSha256"],
        modelDirectory=data["modelDirectory"],
        hasPhysicsRig=data["hasPhysicsRig"],
    )
    if physics_skipped:
        result["physicsSkipped"] = physics_skipped
    if migration:
        result["animationMigration"] = migration
    if not total and not migration:
        result["reason"] = "all-present"
        return result
    if not apply:
        result["dryRun"] = True
        return result

    modules["config:avatar"] = avatar
    if data["hasPhysicsRig"]:
        modules["config:physics"] = physics
    result["targetSha256"] = _write_patch(target_patch, entries, modules, addon_bytes)
    _write_json(target_patch.parent / MARKER, dict(
        contract="hd2-r18-delivery-sync-v2",
        profileId=data["profileId"],
        mode=result["mode"],
        primaryProfile=result["primaryProfile"],
        idMode="independent",
        globalAnimationOverride=False,
        animationCount=animation_count,
        sampleCount=len(samples),
        source=data["sourceSha256"],
        modelDirectory=data["modelDirectory"],
        changes=changes,
        hasPhysicsRig=data["hasPhysicsRig"],
        physicsSkipped=physics_skipped,
        animationMigration=migration,
        patchSha256=result["targetSha256"],
        backupFile=f"{BACKUP_DIR}/{PATCH_NAME}",
    ))
    result["apply"] = True
    result["marker"] = MARKER
    return result


def _write_json(path: Path, value) -> None:
    _write_bytes_preserving_mode(
        path, json.dumps(value, ensure_ascii=False, indent=2).encode("utf-8"))


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="同步单骨架动画配套到 R18 交付包的配置资源")
    parser.add_argument("--animation-dir", type=Path, required=True)
    parser.add_argument("--target-patch", type=Path, required=True)
    parser.add_argument("--apply", action="store_true")
    parser.add_argument("--replace-layouts", action="store_true")
    args = parser.parse_args(argv)
    try:
        result = sync_r18_delivery(args.target_patch, args.animation_dir, args.apply, replace_layouts=args.replace_layouts)
    except Exception as error:  # noqa: BLE001 - CLI 边界统一转 JSON 错误
        print(json.dumps(dict(status="ERROR", error=str(error)), ensure_ascii=False))
        return 2
    print(json.dumps(dict(status="OK", **result), ensure_ascii=False))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
