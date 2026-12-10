"""Managed independent skeleton/profile workflow; stage only, never deploy or rebake."""
from __future__ import annotations
import argparse
import copy
import hashlib
import json
import re
import shutil
import struct
from pathlib import Path
from types import SimpleNamespace
from .constants import ANIMATION_TYPE_ID, STATE_MACHINE_TYPE_ID
from .independent_animation import (CONTRACT, PROFILE_MAGIC, NATIVE_ID, MODULE, LEGACY_MODULE,
    LUA_TYPE, hash64, layout, route_layouts, animation_slots)

COMMON_MODULE = 'mods/hd2modmanager/physbone'
REVISION = 'independent-managed-r10-registry-r2'
ROUTER_VERSION = '1.7.1-test.r10-profile-registry'
TEMPLATE_NAME = 'armor_animation_r10_combined.lua'
RETIRED_MODULES = (LEGACY_MODULE, MODULE)


def digest(path):
    h = hashlib.sha256()
    with Path(path).open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            h.update(block)
    return h.hexdigest()


def read(path):
    return json.loads(Path(path).read_text('utf-8-sig'))


def save(path, data):
    Path(path).write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')


def managed_resources():
    code = (Path(__file__).parent / 'runtime-lua' / TEMPLATE_NAME).read_text('utf-8-sig')
    if not code.startswith('-- HD2-Addon: ' + COMMON_MODULE + '\n') or ROUTER_VERSION not in code or 'Registry.discover(cfg,emit)' not in code:
        raise ValueError('Managed R10 registry template is missing/stale')
    if len(code.encode('utf-8')) + 8 > 4 * 1024 * 1024:
        raise ValueError('Managed Lua exceeds Chef resource ceiling')
    result = [(COMMON_MODULE, code)]
    for module in RETIRED_MODULES:
        result.append((module, '-- HD2-Addon: ' + module + '\nreturn {version="managed-r10-retired-router-r2",update=function()end,render=function()end,shutdown=function()end}\n'))
    return result


def chef_patch_many(path, resources):
    """One boot patch: common merged router/physics plus two retired no-op modules."""
    path = Path(path)
    if path.name.split('.')[0] != '9ba626afa44a3aa3':
        raise ValueError('Chef requires boot archive')
    entries = []
    for module, code in resources:
        raw = code.encode('utf-8')
        data = struct.pack('<II', len(raw), 2) + raw
        if len(data) > 4 * 1024 * 1024:
            raise ValueError('Chef Lua resource ceiling exceeded')
        entries.append((hash64(module), data))
    if len(entries) != 3 or len({key for key, _ in entries}) != len(entries):
        raise ValueError('Managed runtime must contain one active and two retired modules')
    cursor = (104 + len(entries) * 80 + 15) & ~15
    positions = []
    for key, data in entries:
        positions.append(cursor)
        cursor = (cursor + len(data) + 15) & ~15
    raw = bytearray(cursor)
    struct.pack_into('<III', raw, 0, 0xf0000011, 1, len(entries))
    struct.pack_into('<Q', raw, 32, cursor)
    struct.pack_into('<QQII', raw, 80, LUA_TYPE, len(entries), 16, 16)
    for i, ((key, data), at) in enumerate(zip(entries, positions)):
        row = 104 + i * 80
        struct.pack_into('<QQQ', raw, row, key, LUA_TYPE, at)
        struct.pack_into('<I', raw, row + 56, len(data))
        struct.pack_into('<II', raw, row + 68, 16, 16)
        raw[at:at + len(data)] = data
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(raw)
    paths = [path, Path(str(path) + '.gpu_resources'), Path(str(path) + '.stream')]
    for side in paths[1:]:
        side.write_bytes(b'')
    from .archive import TocArchive
    parsed = TocArchive.parse_parts(raw)
    if len(parsed.entries) != 3 or any(bytes(parsed.get_entry(key, LUA_TYPE).toc_data) != data for key, data in entries):
        raise ValueError('Managed runtime TOC readback differs')
    return paths


def metadata_fields(profile, namespace):
    return dict(importRevision=REVISION, routerModule=COMMON_MODULE,
        routerResourceId=f'{hash64(COMMON_MODULE):016x}', managedRegistryRevision=REVISION,
        managedRouterVersion=ROUTER_VERSION, managedPhysicsVersion='2.3.21-test.r10-route-rollback',
        managedCompatVersion='1.3.13-test.r9-cohort', activeRouterCount=1,
        retiredRouterResourceIds=[f'{hash64(x):016x}' for x in RETIRED_MODULES],
        registeredProfileId=profile, profileResourceId=f'{hash64(namespace + "/route_profile"):016x}',
        profileDataOnly=True, legacyTestRoutersMutuallyExclusive=True)


def mark_profile_data_only(meta):
    """Mark a companion that ships route-profile data only, with no automatic Lua patch.

    R15/R17 physical Lua consumes the profile registration directly. Keeping the old
    active/retired router fields would be misleading (and would make auditors expect a
    Lua resource that is intentionally absent), so clear the active-router contract.
    """
    meta['autoLuaEnabled'] = False
    meta['routerMode'] = 'profile-data-only'
    meta['activeRouterCount'] = 0
    meta['profileDataOnly'] = True
    meta.pop('autoLuaPatch', None)
    return meta


def patch_rows(path):
    path = Path(path)
    with path.open('rb') as stream:
        header = stream.read(72)
        if len(header) != 72:
            raise ValueError('Short patch header')
        magic, nt, count = struct.unpack_from('<III', header)
        if magic != 0xf0000011 or nt > 4096 or count > 100000:
            raise ValueError('Invalid patch table')
        table = stream.read(nt * 32 + count * 80)
        if len(table) != nt * 32 + count * 80:
            raise ValueError('Short patch table')
        for i in range(count):
            row = struct.unpack_from('<QQQQQQQIIIIII', table, nt * 32 + i * 80)
            if row[2] < 72 + len(table) or row[2] + row[7] > path.stat().st_size:
                raise ValueError('Invalid resource payload range')
            yield dict(fileId=row[0], typeId=row[1], offset=row[2], size=row[7], path=path)


def payload(row):
    with row['path'].open('rb') as stream:
        stream.seek(row['offset'])
        raw = stream.read(row['size'])
    if len(raw) != row['size']:
        raise ValueError('Short resource payload')
    return raw


def _route_context(model_payload, animation):
    from .single_skeleton import _require_current_patch_alignment
    _require_current_patch_alignment(model_payload)
    meta = read(animation / 'independent-animation.json')
    report = read(animation / 'build-report.json')
    marker = read(model_payload / 'single-skeleton.json')
    runtime_marker = read(animation / 'single-skeleton.json')
    if meta.get('contract') != CONTRACT or report.get('status') != 'complete' or meta.get('independentAnimationCount') != 3180:
        raise ValueError('Complete independent companion required')
    bind_sha = digest(model_payload / 'single-hd2-bind.json')
    if not bind_sha == marker['bindSha256'] == runtime_marker['bindSha256'] == meta['bindSha256']:
        raise ValueError('Real bind changed; update the full independent skeleton before syncing a profile')
    if digest(model_payload / 'single-config.toml') != meta.get('sourceModelConfigSha256', marker['configSha256']):
        raise ValueError('Model effective-input configuration changed; rebuild the independent skeleton first')
    if not digest(animation / 'single-config.toml') == meta['configSha256'] == runtime_marker['configSha256']:
        raise ValueError('Effective animation configuration SHA differs')
    if digest(animation / 'standard-input.toml') != report['standardConfigSha256']:
        raise ValueError('Standard processing snapshot SHA differs')
    old = read(animation / 'animation-route-profile.json')
    namespace = meta['namespace']
    profile = namespace.rsplit('/', 1)[-1]
    if set(old['profiles']) != {profile} or old['profiles'][profile]['machineId'] != f'{hash64(namespace + "/state_machine"):016x}':
        raise ValueError('Profile/FSM namespace differs')
    summary = next((x for x in old['profileSummary'] if x.get('id') == profile), None)
    if not summary or summary.get('bindSha256') != bind_sha or summary.get('effectiveConfigSha256') != meta['configSha256']:
        raise ValueError('Profile bind/config certificate differs')
    return meta, report, bind_sha, old, namespace, profile


def _refresh_layout_map(model_payload, model_root, old, profile):
    native = old['layouts'][f'{NATIVE_ID:016x}']
    bind = read(model_payload / 'single-hd2-bind.json')
    if len(bind['driverHashes']) != native['count']:
        raise ValueError('Driver bind/native layout differs')
    bones = SimpleNamespace(names=['root', 'boss', 'hips'], hashes=[bind['driverHashes'][n['index']-1] for n in native['nodes']])
    full = copy.deepcopy(old)
    full['layouts'] = {f'{NATIVE_ID:016x}': native}
    full['layouts'].update(route_layouts(model_payload, model_root, bones, profile))
    # Complete rebuild of the layout map drops removed armor aliases; no stale profile append.
    return full


def _registration_payload(route):
    text = PROFILE_MAGIC + json.dumps(route, separators=(',', ':'), ensure_ascii=True) + '\n]=]\nreturn {}'
    raw = text.encode('utf-8')
    return struct.pack('<II', len(raw), 2) + raw


def refresh_layouts(model_payload, model_root, animation, model_id=None, apply=False):
    """Repair the layout-only registration of a managed, already imported companion."""
    from .independent_animation import chef_patch_bytes
    from .r17_delivery_sync import _write_bytes_preserving_mode
    model_payload, model_root, animation = map(lambda p: Path(p).resolve(), (model_payload, model_root, animation))
    meta, report, _, old, namespace, profile = _route_context(model_payload, animation)
    if model_id and meta.get('sourceModelNodeId', model_id) != model_id:
        raise ValueError('动画配套登记的来源模型与配置页模型不符')
    name = meta['profilePatch']
    if not isinstance(name, str) or not re.fullmatch(r'9ba626afa44a3aa3\.patch_[0-9]+', name):
        raise ValueError('动画配套的 profile patch 文件名不合法')
    patch = animation / name
    rows = list(patch_rows(patch))
    if len(rows) != 1 or rows[0]['fileId'] != hash64(namespace + '/route_profile') or rows[0]['typeId'] != LUA_TYPE:
        raise ValueError('动画配套的 profile patch 含非登记资源，未覆盖任何文件')
    raw = payload(rows[0])
    opener = PROFILE_MAGIC.encode('utf-8')
    terminator = b'\n]=]\nreturn {}'
    if (len(raw) < 8 or struct.unpack_from('<II', raw) != (len(raw) - 8, 2)
            or not raw[8:].startswith(opener) or not raw.endswith(terminator)
            or json.loads(raw[8+len(opener):-len(terminator)]) != old):
        raise ValueError('动画配套的 profile patch 和 JSON 登记不一致')
    patch_report, = (row for row in report['files'] if row['name'] == name)
    if patch_report['sha256'].lower() != digest(patch):
        raise ValueError('动画配套的 profile patch 校验和不同')
    full = _refresh_layout_map(model_payload, model_root, old, profile)
    result = dict(changed=full != old, layouts=len(full['layouts']), rebaked=False)
    updates = {}
    def add_json(name, data):
        updates[animation / name] = (json.dumps(data, ensure_ascii=False, indent=2) + '\n').encode('utf-8')
    if result['changed']:
        updates[patch] = chef_patch_bytes(_registration_payload(full), namespace + '/route_profile')
        patch_report['sha256'] = hashlib.sha256(updates[patch]).hexdigest()
        add_json('animation-route-profile.json', full)
    if meta.get('routeModelDirectory') != str(model_root) or (model_id and not meta.get('sourceModelNodeId')):
        meta['routeModelDirectory'] = str(model_root)
        if model_id:
            meta['sourceModelNodeId'] = model_id
        report['independentResources'] = meta
        add_json('independent-animation.json', meta)
    if updates:
        add_json('build-report.json', report)
    result['changed'] = bool(updates)
    if apply and updates:
        before = {path: path.read_bytes() for path in updates}
        written = []
        try:
            for path, data in updates.items():
                if path.read_bytes() != before[path]:
                    raise ValueError('动画配套在同步期间被其它操作修改，请重试')
                _write_bytes_preserving_mode(path, data)
                written.append(path)
        except Exception:
            for path in reversed(written):
                _write_bytes_preserving_mode(path, before[path])
            raise
    return result


def sync_profile(model_payload, model_root, animation, output, model_id=None):
    model_payload, model_root, animation, output = map(lambda p: Path(p).resolve(), (model_payload, model_root, animation, output))
    if output == animation or output.is_relative_to(animation) or output == model_root or output.is_relative_to(model_root):
        raise ValueError('Profile sync requires a separate staging output')
    if output.exists() and any(output.iterdir()):
        raise ValueError('Staging output must be empty; existing companions are never edited in place')
    meta, report, bind_sha, old, namespace, profile = _route_context(model_payload, animation)
    rows = []
    for path in sorted(animation.glob('*.patch_*')):
        if path.suffix not in ('.gpu_resources', '.stream'):
            rows.extend(patch_rows(path))
    animation_rows = [x for x in rows if x['typeId'] == ANIMATION_TYPE_ID]
    machine_rows = [x for x in rows if x['typeId'] == STATE_MACHINE_TYPE_ID]
    expected_ids = {int(old['profiles'][profile]['animationIdsHex'][i:i+16], 16) for i in range(0, len(old['profiles'][profile]['animationIdsHex']), 16)}
    if len(animation_rows) != 3180 or {x['fileId'] for x in animation_rows} != expected_ids or len(machine_rows) != 1:
        raise ValueError('Independent animation/FSM coverage differs')
    machine = machine_rows[0]
    if machine['fileId'] != hash64(namespace + '/state_machine'):
        raise ValueError('Extra FSM resource ID differs')
    machine_raw = payload(machine)
    slots = animation_slots(machine_raw)
    if len(slots) != meta['parsedReferenceSlots'] or not {struct.unpack_from('<Q', machine_raw, at)[0] for at in slots} <= expected_ids:
        raise ValueError('FSM dependency contract differs')
    full = _refresh_layout_map(model_payload, model_root, old, profile)
    output.mkdir(parents=True, exist_ok=True)
    for name in ('single-config.toml', 'standard-input.toml', 'single-skeleton.json', 'manifest.json'):
        source = animation / name
        if source.is_file():
            shutil.copyfile(source, output / name)
    files = []
    for name, source in (('18235e0c9ec0e636.patch_0', animation_rows[0]['path']), ('18235e0c9ec0e636.patch_1', machine['path'])):
        if any(x['path'] != animation_rows[0]['path'] for x in animation_rows):
            raise ValueError('Independent animations must share one bounded patch')
        target = output / name
        before = digest(source)
        shutil.copyfile(source, target)
        if digest(target) != before:
            raise ValueError('Animation/FSM payload copy differs')
        files.append(target)
        for suffix in ('.gpu_resources', '.stream'):
            side = Path(str(source) + suffix)
            target_side = Path(str(target) + suffix)
            if side.exists():
                shutil.copyfile(side, target_side)
            else:
                target_side.write_bytes(b'')
            files.append(target_side)
    # No automatic Lua patch: the route profile is consumed directly by R15/R17
    # physical Lua. Do not emit or copy 9ba626afa44a3aa3.patch_0 here.
    from .independent_animation import chef_patch
    profile_patch = output / '9ba626afa44a3aa3.patch_1'
    files.extend(chef_patch(profile_patch, _registration_payload(full), namespace + '/route_profile'))
    meta.update(metadata_fields(profile, namespace), routeModelDirectory=str(model_root), payloadUnchanged=True,
        sourceModelConfigSha256=digest(model_payload / 'single-config.toml'))
    mark_profile_data_only(meta)
    # The staged names, not the imported ones, are the consumers this sync produces.
    # Import normalization may have renamed the old profile patch to patch_0; keeping that
    # stale name here fails the C# companion validation ("额外 patch 消费者不完整") even
    # though the profile patch was written correctly.
    meta['extraSkeletonPatch'] = '18235e0c9ec0e636.patch_1'
    meta['profilePatch'] = profile_patch.name
    # Fail here, with the file list in hand, instead of letting the manager reject the
    # staged companion later with an opaque "额外 patch 消费者不完整".
    emitted = {path.name for path in files}
    for key in ('extraSkeletonPatch', 'profilePatch'):
        if meta[key] not in emitted:
            raise ValueError(f'Staged {key} {meta[key]} is not among emitted consumers')
    if 'autoLuaPatch' in meta:
        raise ValueError('profile-data-only companion must not declare autoLuaPatch')
    if model_id:
        meta['sourceModelNodeId'] = model_id
    report['independentResources'] = meta
    report['files'] = [dict(name=path.name, sha256=digest(path)) for path in files]
    save(output / 'animation-route-profile.json', full)
    save(output / 'independent-animation.json', meta)
    save(output / 'build-report.json', report)
    return dict(status='PROFILE_SYNC_STAGED', bindSha256=bind_sha, configSha256=meta['configSha256'],
        profile=profile, layouts=len(full['layouts']), payloadUnchanged=True, rebaked=False,
        sourceModelNodeId=meta.get('sourceModelNodeId'), output=str(output), routerVersion=ROUTER_VERSION,
        actualPatchConsumers=len(files), gameDeployed=False)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=['sync-profile', 'refresh-layouts'])
    parser.add_argument('--model-directory', type=Path, required=True)
    parser.add_argument('--route-model-directory', type=Path, required=True)
    parser.add_argument('--animation-directory', type=Path, required=True)
    parser.add_argument('--output', type=Path)
    parser.add_argument('--apply', action='store_true')
    parser.add_argument('--source-model-node-id')
    args = parser.parse_args(argv)
    if args.action == 'refresh-layouts':
        if args.output:
            parser.error('--output is only for sync-profile')
        result = refresh_layouts(args.model_directory, args.route_model_directory, args.animation_directory,
                                 args.source_model_node_id, args.apply)
    else:
        if not args.output or args.apply:
            parser.error('sync-profile requires --output and does not accept --apply')
        result = sync_profile(args.model_directory, args.route_model_directory, args.animation_directory,
                              args.output, args.source_model_node_id)
    print(json.dumps(result, ensure_ascii=False))
    return 0
