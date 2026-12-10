"""主骨架（primary skeleton）客户端打包链路工具。

设计边界（与本仓库既有约定一致）：
  * 只读/重写受管库内的单骨架动画配套目录，绝不写游戏 data 目录、不重烘动画、
    不改任何已接受的 R15/R17 物理节点源码的语义（只做 R7Layouts 幂等追加）。
  * 官方骨架 ID 的权威来源是 build-report.json 的 animations[].id（3180 个、
    已排序的原生 avatar 动画 ID），与 output/9ba626afa44a3aa3.patch_0 一致。
  * 独立 ID 与官方 ID 的映射是确定性的（已对 test11 逐位验证 3180/3180）：
        independent = hash64(namespace + '/animations/' + official)
    patch_0 的 TOC 行顺序与 build-report.animations 顺序逐位一致。
  * v2 起，`official` 只表示“选中主路由 profile”，不再覆盖官方动画 ID。
    所有单骨架动画始终使用独立命名空间 ID；原生/未配置模型继续命中官方 ID。
    旧 v1 的 official 全局覆盖会在下一次 primary-id / sync-r18 前迁移回独立 ID，
    3180 个动画负载逐行 SHA 保持不变。

对外 CLI（由 HD2ModManager 客户端通过 runtime python 调用）：
  primary-id       --animation-dir DIR --mode official|independent [--apply]
                    选择/取消主路由；official 不再改写官方动画 ID。缺省预演。
  physics-append   --lua PATH --animation-dir DIR [--profile NAME] [--dry-run]
                    把动画配套的 layout 物理配置幂等追加到目标 Lua 的 R7Layouts。
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import stat
import struct
from contextlib import contextmanager
from pathlib import Path

from .archive import TocArchive
from .constants import ANIMATION_TYPE_ID
from .independent_animation import hash64

ANIMATION_PATCH = '18235e0c9ec0e636.patch_0'
EXPECTED_COUNT = 3180
PRIMARY_MARKER = 'primary-skeleton.json'
BACKUP_DIR = '.primary-backup'  # 点开头，部署枚举会跳过隐藏文件


def _sha(raw: bytes) -> str:
    return hashlib.sha256(raw).hexdigest()


def _read_json(path: Path):
    return json.loads(Path(path).read_text('utf-8-sig'))


@contextmanager
def _writable(path: Path):
    """临时解除受管资源的只读位；退出时恢复原权限（含写入失败路径）。"""
    path = Path(path)
    original_mode = path.stat().st_mode
    if original_mode & stat.S_IWRITE:
        yield
        return
    os.chmod(path, original_mode | stat.S_IWRITE)
    try:
        yield
    finally:
        try:
            os.chmod(path, original_mode)
        except OSError:
            pass


def _write_json(path: Path, value) -> None:
    path = Path(path)
    payload = json.dumps(value, ensure_ascii=False, indent=2) + '\n'
    if path.exists():
        with _writable(path):
            path.write_text(payload, encoding='utf-8')
    else:
        path.write_text(payload, encoding='utf-8')


def _official_ids(animation_dir: Path) -> list[int]:
    """返回与 patch_0 TOC 顺序一致的官方动画 ID 列表。"""
    report = _read_json(animation_dir / 'build-report.json')
    animations = report.get('animations')
    if not isinstance(animations, list) or len(animations) != EXPECTED_COUNT:
        raise ValueError('build-report 缺少完整 3180 条动画清单')
    return [int(item['id'], 16) for item in animations]


def _namespace(animation_dir: Path) -> str:
    meta = _read_json(animation_dir / 'independent-animation.json')
    ns = meta.get('namespace')
    if not isinstance(ns, str) or not ns.startswith('mods/hd2modmanager/single/'):
        raise ValueError('配套缺少独立骨架 namespace')
    return ns


def _independent_ids(namespace: str, official_ids: list[int]) -> list[int]:
    return [hash64(f'{namespace}/animations/{oid:016x}') for oid in official_ids]


def _toc_rows(raw: bytes) -> list[tuple[int, int, int, int, int, int, int, int, int, int]]:
    """解析 patch 的 TOC 行，返回 (fid,tid,toc_off,stream_off,gpu_off,u1,u2,toc_size,stream_size,gpu_size)。"""
    magic, type_count, file_count, _unknown = struct.unpack_from('<IIII', raw, 0)
    if magic != 0xF0000011 or type_count < 1 or file_count > 100000:
        raise ValueError('patch 头部无效')
    start = 72 + type_count * 32
    if start + file_count * 80 > len(raw):
        raise ValueError('patch TOC 越界')
    rows = []
    for i in range(file_count):
        row = start + i * 80
        fid, tid, toc_off, stream_off, gpu_off, u1, u2 = struct.unpack_from('<QQQQQQQ', raw, row)
        toc_size, stream_size, gpu_size = struct.unpack_from('<III', raw, row + 56)
        rows.append((fid, tid, toc_off, stream_off, gpu_off, u1, u2, toc_size, stream_size, gpu_size))
    return rows


def _primary_marker(animation_dir: Path) -> dict:
    path = animation_dir / PRIMARY_MARKER
    if not path.is_file():
        return {}
    try:
        value = _read_json(path)
    except (OSError, ValueError, json.JSONDecodeError):
        return {}
    return value if isinstance(value, dict) else {}


def _patch_state(animation_dir: Path) -> dict:
    patch = animation_dir / ANIMATION_PATCH
    if not patch.is_file():
        raise ValueError('缺少骨架动画 patch_0：' + str(patch))
    raw = patch.read_bytes()
    rows = _toc_rows(raw)
    anim_rows = [r for r in rows if r[1] == ANIMATION_TYPE_ID]
    if len(anim_rows) != EXPECTED_COUNT:
        raise ValueError(f'patch_0 动画条目应为 {EXPECTED_COUNT}，实际 {len(anim_rows)}')
    official_ids = _official_ids(animation_dir)
    official = set(official_ids)
    independent = set(_independent_ids(_namespace(animation_dir), official_ids))
    ids = {r[0] for r in anim_rows}
    id_mode = 'official' if ids == official else ('independent' if ids == independent else 'unknown')
    marker = _primary_marker(animation_dir)
    selected_mode = marker.get('mode') if marker.get('mode') in ('official', 'independent') else None
    mode = selected_mode or ('official' if id_mode == 'official' else 'independent')
    return dict(mode=mode, idMode=id_mode, globalAnimationOverride=id_mode == 'official',
                migrationRequired=id_mode != 'independent', markerContract=marker.get('contract'),
                count=len(anim_rows), fileSha256=_sha(raw))


def primary_id(animation_dir: Path, mode: str, apply: bool) -> dict:
    """选择主路由 profile；动画 ID 始终独立，旧 official 全局覆盖只做单向迁移。"""
    if mode not in ('official', 'independent'):
        raise ValueError('mode 只能是 official 或 independent')
    animation_dir = Path(animation_dir).resolve()
    state = _patch_state(animation_dir)
    if state['idMode'] == 'unknown':
        raise ValueError('动画 patch_0 的 ID 既不是完整官方集合，也不是当前 namespace 的独立集合')
    ns = _namespace(animation_dir)
    official_ids = _official_ids(animation_dir)              # 与 TOC 行顺序一致
    independent_ids = _independent_ids(ns, official_ids)
    id_changes = EXPECTED_COUNT if state['idMode'] == 'official' else 0
    remap = dict(zip(official_ids, independent_ids)) if id_changes else {}

    marker = dict(
        contract='hd2-primary-skeleton-v2',
        mode=mode,
        idMode='independent',
        globalAnimationOverride=False,
        namespace=ns,
        animationCount=EXPECTED_COUNT,
        animationPatch=ANIMATION_PATCH,
        backupFile=f'{BACKUP_DIR}/{ANIMATION_PATCH}',
    )
    old_marker = _primary_marker(animation_dir)
    # targetSha256 describes the post-migration patch. It must not participate in
    # the pre-migration marker comparison, otherwise every identical v2 call
    # reports a change. A missing/stale hash still forces one marker refresh.
    old_contract = {key: value for key, value in old_marker.items() if key != 'targetSha256'}
    marker_changed = old_contract != marker or old_marker.get('targetSha256') is None
    if id_changes == 0 and old_marker.get('targetSha256') not in (None, state['fileSha256']):
        marker_changed = True
    changed = id_changes > 0 or marker_changed
    if not changed:
        # currentMode 是"当前真正生效的模式"（含无 marker 时按动画 ID 推断的结果），
        # 客户端用它显示开关；mode 仍是本次请求的参数，不能拿来判断现状。
        return {**state, 'currentMode': state['mode'], 'changed': False,
                'alreadyApplied': True, 'idChanges': 0, 'markerChanged': False}

    patch = animation_dir / ANIMATION_PATCH
    raw = bytearray(patch.read_bytes())
    if id_changes:
        rows = _toc_rows(raw)
        # 记录每个 TOC 行的负载 SHA（按行号），改写后按同一行号校验字节未变。
        payload_sha_by_row: dict[int, str] = {}
        magic, type_count, file_count, _unknown = struct.unpack_from('<IIII', raw, 0)
        start = 72 + type_count * 32
        for index, row in enumerate(rows):
            fid, tid, toc_off, stream_off, gpu_off, u1, u2, toc_size, stream_size, gpu_size = row
            if tid != ANIMATION_TYPE_ID:
                continue
            if fid not in remap:
                raise ValueError(f'动画资源 ID 未在映射表中：{fid:016x}')
            payload_sha_by_row[index] = _sha(bytes(raw[toc_off:toc_off + toc_size]))
            struct.pack_into('<Q', raw, start + index * 80, remap[fid])

        # 回读校验：ID 集合正确 + 每个 TOC 行的动画字节负载逐行不变。
        check_rows = _toc_rows(raw)
        check_ids = {r[0] for r in check_rows if r[1] == ANIMATION_TYPE_ID}
        if check_ids != set(independent_ids):
            raise ValueError('迁移后 ID 集合与 namespace 独立集合不符')
        for index, expected in payload_sha_by_row.items():
            row = check_rows[index]
            toc_off, toc_size = row[2], row[7]
            if _sha(bytes(raw[toc_off:toc_off + toc_size])) != expected:
                raise ValueError(f'TOC 行 {index} 的动画字节负载被意外改变')

    result = dict(changed=True, mode=mode, currentMode=state['mode'], fromMode=state['mode'], toMode=mode,
                  fromIdMode=state['idMode'], toIdMode='independent', globalAnimationOverride=False,
                  idChanges=id_changes, markerChanged=marker_changed, count=state['count'])
    if not apply:
        return {**result, 'wouldChange': True, 'fileSha256': state['fileSha256']}

    if id_changes:
        backup = animation_dir / BACKUP_DIR
        backup.mkdir(parents=True, exist_ok=True)
        backup_patch = backup / ANIMATION_PATCH
        if not backup_patch.exists():
            backup_patch.write_bytes(patch.read_bytes())  # 首次改写前的原始字节快照
        with _writable(patch):
            patch.write_bytes(raw)
    marker['targetSha256'] = _sha(raw)
    _write_json(animation_dir / PRIMARY_MARKER, marker)
    return {**result, 'apply': True, 'fileSha256': _sha(raw), 'marker': PRIMARY_MARKER,
            'migrationApplied': id_changes > 0}


# ---------------------------------------------------------------------------
# 物理配置追加（需求4）：幂等追加 layout 到 Lua 的 R7Layouts，版本无关
# ---------------------------------------------------------------------------

ANCHOR = 'local R7Layouts={'
CHEF_LUA_LIMIT = 4 * 1024 * 1024
CHEF_LUA_PREFIX_BYTES = 8
_LUA_TOKEN = re.compile(r"""--|['"]|\[=*\[""")
_LUA_LONG_OPEN = re.compile(r'\[=*\[')
_LUA_QUOTE_OR_ESCAPE = re.compile(r"""[\\'"]""")
_LUA_EOL = re.compile(r'\r\n|[\r\n]')


def _strip_lua_comments(text: str) -> str:
    """Reclaim only comment bytes, preserving the Chef header, tokens and strings."""
    header, newline, body = text.partition('\n')
    if not header.startswith('-- HD2-Addon: ') or not newline:
        raise ValueError('Lua 缺少 Chef addon 首行，拒绝去注释')

    def long_end(opening: re.Match) -> int:
        close = opening[0].replace('[', ']')
        end = body.find(close, opening.end())
        if end < 0:
            raise ValueError('Lua 长字符串或注释未闭合，拒绝去注释')
        return end + len(close)

    out = [header, newline]
    pos = kept = 0
    while (match := _LUA_TOKEN.search(body, pos)) is not None:
        pos = match.end()
        if match[0] == '--':
            out.append(body[kept:match.start()])
            opening = _LUA_LONG_OPEN.match(body, pos)
            if opening is not None:
                pos = long_end(opening)
                # A block comment is a separator: removing it cannot join tokens.
                out.append(' ')
                out.extend(_LUA_EOL.findall(body, opening.end(), pos))
            else:
                eol = _LUA_EOL.search(body, pos)
                pos = eol.start() if eol is not None else len(body)
            kept = pos
        elif match[0].startswith('['):
            pos = long_end(match)
        else:
            while (special := _LUA_QUOTE_OR_ESCAPE.search(body, pos)) is not None:
                pos = special.end()
                if special[0] == match[0]:
                    break
                if special[0] == '\\':
                    pos += 1
            else:
                raise ValueError('Lua 引号字符串未闭合，拒绝去注释')
    out.append(body[kept:])
    return ''.join(out)


def _fit_physics_lua(text: str, label: str) -> tuple[bytes, bool]:
    """Return the exact bytes to write, preserving executable Lua and registry data."""
    payload = text.encode('utf-8')
    if len(payload) + CHEF_LUA_PREFIX_BYTES <= CHEF_LUA_LIMIT:
        return payload, False
    payload = _strip_lua_comments(text).encode('utf-8')
    size = len(payload) + CHEF_LUA_PREFIX_BYTES
    if size > CHEF_LUA_LIMIT:
        raise ValueError(f'{label} 去除注释后仍超过 Chef 4 MiB 限额：{size} > {CHEF_LUA_LIMIT} 字节（含版本头）')
    return payload, True


def _lua_value(value) -> str:
    if value is None:
        return 'nil'
    if value is True:
        return 'true'
    if value is False:
        return 'false'
    if isinstance(value, (int, float)):
        return repr(value)
    if isinstance(value, str):
        return json.dumps(value, ensure_ascii=True)
    if isinstance(value, list):
        return '{' + ','.join(_lua_value(v) for v in value) + '}'
    return '{' + ','.join('[' + _lua_value(str(k)) + ']=' + _lua_value(v) for k, v in sorted(value.items())) + '}'


def _layout_entries(animation_dir: Path, profile: str | None) -> dict[str, dict]:
    """从 animation-route-profile.json 提取可追加的 layout 条目。

    只取物理节点可直接消费的字段（kind/count/profile/unitPayloadSha256），格式与
    R17/R15 既有 test01/test07 条目一致。driverRecords/contract 不在单骨架动画
    配套里生成，故不伪造；物理节点按 unitPayloadSha256 绑定既有 rig。
    """
    ar = _read_json(Path(animation_dir) / 'animation-route-profile.json')
    layouts = ar.get('layouts') or {}
    result: dict[str, dict] = {}
    for rid, spec in layouts.items():
        rid = str(rid).lower()
        if len(rid) != 16 or any(c not in '0123456789abcdef' for c in rid):
            continue
        item = {k: spec[k] for k in ('kind', 'count', 'profile', 'unitPayloadSha256') if k in spec}
        if profile and not item.get('profile'):
            item['profile'] = profile
        if item.get('kind') == 'native_avatar':
            continue  # 原生 avatar 条目在 R17/R15 里已有，避免覆盖
        if not item.get('unitPayloadSha256') or not item.get('count'):
            continue
        result[rid] = item
    return result


def _find_table_end(text: str, start: int) -> int:
    depth = 0
    i = start
    in_string = False
    escape = False
    while i < len(text):
        c = text[i]
        if in_string:
            if escape:
                escape = False
            elif c == '\\':
                escape = True
            elif c == '"':
                in_string = False
        else:
            if c == '"':
                in_string = True
            elif c == '{':
                depth += 1
            elif c == '}':
                depth -= 1
                if depth == 0:
                    return i
        i += 1
    raise ValueError('R7Layouts 表缺少闭合括号')


def _sync_layout_table(table: str, entries: dict, owner: str | None, *, preserve_foreign: bool = True):
    """Update a generated Lua layout table, without editing any other Lua logic."""
    rows = {}
    changed = 0
    pos = 1
    while pos < len(table) - 1:
        match = re.match(r'\s*\["([0-9a-f:]+)"\]\s*=\s*', table[pos:])
        if not match:
            if not table[pos:-1].strip():
                break
            raise ValueError('格式不支持：layout Lua 表含非标准条目')
        rid = match[1]
        start = pos + match.end()
        stop = _find_table_end(table, start) + 1
        value = table[start:stop]
        owned = owner and re.search(r'\["profile"\]\s*=\s*' + re.escape(_lua_value(owner)), value)
        if owned and rid not in entries:
            changed += 1
        else:
            rows[rid] = value
            if rid in entries:
                # R15/R17 may have extra contract fields on a certified existing layout.
                # Keep those if its Unit identity hasn't changed; never reuse them for other bytes.
                item = entries[rid]
                checksum = item.get('unitPayloadSha256')
                rendered = _lua_value(item)
                keep = preserve_foreign and checksum and _lua_value(checksum) in value and re.search(
                    r'\["count"\]\s*=\s*' + str(item['count']) + r'(?=[,}])', value)
                if not keep and value != rendered:
                    rows[rid] = rendered
                    changed += 1
        pos = stop
        while table[pos].isspace():
            pos += 1
        if table[pos] == ',':
            pos += 1
        elif pos != len(table) - 1:
            raise ValueError('格式不支持：layout Lua 表缺少分隔符')
    for rid, spec in sorted(entries.items()):
        if rid not in rows:
            rows[rid] = _lua_value(spec)
            changed += 1
    return ('{' + ','.join(f'["{rid}"]={value}' for rid, value in rows.items()) + '}' if changed else table), changed


def _refresh_runtime_build_info(lua_path: Path) -> bool:
    """随包骨架 Lua 被改写后同步 build-info 哈希；非随包路径不做任何事。"""
    lua_path = Path(lua_path).resolve()
    if lua_path.parent.name != 'skeleton-lua' or lua_path.parent.parent.name != 'anim_batch_mod':
        return False
    bundle = lua_path.parent.parent
    info_path = bundle / 'build-info.json'
    if not info_path.is_file():
        return False
    info = _read_json(info_path)
    rows = info.get('files')
    if not isinstance(rows, list):
        return False
    relative_name = f'skeleton-lua/{lua_path.name}'
    updated = False
    for row in rows:
        if isinstance(row, dict) and row.get('name') == relative_name:
            row['sha256'] = _sha(lua_path.read_bytes())
            updated = True
            break
    if updated:
        _write_json(info_path, info)
    return updated


def physics_append(lua_path: Path, animation_dir: Path, profile: str | None = None, dry_run: bool = False, *, replace_layouts: bool = False) -> dict:
    """同步 R7Layouts；只有调用方确认该 profile 独占配置时才移除过期别名。"""
    lua_path = Path(lua_path).resolve()
    if not lua_path.is_file():
        raise ValueError('目标 Lua 不存在：' + str(lua_path))
    raw = lua_path.read_bytes()
    text = raw.decode('utf-8-sig').replace('\r\n', '\n').replace('\r', '\n')
    anchor = text.find(ANCHOR)
    if anchor < 0:
        raise ValueError('目标 Lua 缺少 R7Layouts 锚点（格式不符，拒绝写入）')
    brace = anchor + len(ANCHOR) - 1
    end = _find_table_end(text, brace)
    table = text[brace:end + 1]

    entries = _layout_entries(Path(animation_dir).resolve(), profile)
    if not entries:
        raise ValueError('动画配套没有可追加的物理 layout 配置')

    new_table, changed = _sync_layout_table(table, entries, profile if replace_layouts else None)
    if not changed and len(raw) + CHEF_LUA_PREFIX_BYTES <= CHEF_LUA_LIMIT:
        return dict(changed=False, reason='all-present', lua=str(lua_path), entries=len(entries))

    new_text = text[:brace] + new_table + text[end + 1:]
    payload, compacted = _fit_physics_lua(new_text, lua_path.name)
    result = dict(changed=True, appendCount=changed, lua=str(lua_path),
                  entries=len(entries), dryRun=dry_run, compactedPhysical=compacted,
                  luaResourceBytes=len(payload) + CHEF_LUA_PREFIX_BYTES)
    if not dry_run:
        with _writable(lua_path):
            # Binary output prevents Windows from inserting uncounted CRLF bytes.
            lua_path.write_bytes(payload)
        result['fileSha256'] = _sha(lua_path.read_bytes())
        result['buildInfoUpdated'] = _refresh_runtime_build_info(lua_path)
    return result


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest='action', required=True)

    p1 = sub.add_parser('primary-id')
    p1.add_argument('--animation-dir', type=Path, required=True)
    p1.add_argument('--mode', choices=['official', 'independent'], required=True)
    p1.add_argument('--apply', action='store_true')

    p2 = sub.add_parser('physics-append')
    p2.add_argument('--lua', type=Path, required=True)
    p2.add_argument('--animation-dir', type=Path, required=True)
    p2.add_argument('--profile', default=None)
    p2.add_argument('--dry-run', action='store_true')
    p2.add_argument('--replace-layouts', action='store_true')

    args = parser.parse_args(argv)
    try:
        if args.action == 'primary-id':
            result = primary_id(args.animation_dir, args.mode, args.apply)
        else:
            result = physics_append(args.lua, args.animation_dir, args.profile, args.dry_run, replace_layouts=args.replace_layouts)
    except Exception as error:  # noqa: BLE001 - CLI 边界统一转 JSON 错误
        print(json.dumps(dict(status='ERROR', error=str(error)), ensure_ascii=False))
        return 2
    print(json.dumps(dict(status='OK', **result), ensure_ascii=False))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
