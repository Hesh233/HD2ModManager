"""Replace/append custom animations inside one single-skeleton animation companion.

The upload is a patch payload (or a ZIP of patch payloads) that carries ANIMATION
resources. Only animation resources are taken: every other resource type, Unit or
FSM, is ignored because the companion already owns the rig and the state machine.

Each uploaded clip is re-baked with the companion's *own* effective config, so the
result matches the accepted single route. Identity is preserved by mapping the
uploaded native animation ID onto the companion namespace:

    independent = hash64(namespace + '/animations/<native:016x>')

which is exactly the mapping the full bake used. An upload whose IDs are not part
of the companion's baked set cannot be mapped, so the whole task fails instead of
silently writing an animation the state machine never references.

Two commit shapes:

* ``rewrite`` — replace the payload of those animation resources inside the base
  extra-skeleton patch. Irreversible byte rewrite of the existing patch.
* ``overlay`` — write the same resource IDs into a **standalone patch of its own**
  (``<archive>.patch_0``) that the caller turns into an independent library entry
  placed after the base companion in the profile. The deployment planner renumbers
  patch indexes per archive by profile order, so that entry gets a higher target
  index and the engine resolves these animations last. The base patch stays
  untouched.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import sys
import tempfile
import time
import zipfile
from pathlib import Path

from .archive import InlinePatchWriter, PackageStore, ResourceIndex, TocArchive, TocEntry
from .constants import ANIMATION_TYPE_ID, BONE_TYPE_ID, STATE_MACHINE_TYPE_ID, UNIT_TYPE_ID
from .formats import AnimationData, BonesData, UnitData
from .independent_animation import hash64
from .playback_reference import NormalPlaybackReference
from .processor import ModConfig, modify_animation_with_world_compensation
from .single_animation_compaction import compact_single_animation

SKIP_SUFFIXES = ('.gpu_resources', '.stream')
MODES = ('rewrite', 'overlay')
REFERENCE_UNIT = 0x4d1c334d294dfa97


def _progress(phase, done, total, message):
    text = str(message).replace('\r', ' ').replace('\n', ' ').strip()
    print(f'#progress {phase} {done} {total} {text}', file=sys.stderr, flush=True)


def _sha(raw):
    return hashlib.sha256(raw).hexdigest()


def _is_patch(path):
    name = path.name
    if name.endswith(SKIP_SUFFIXES) or '.patch_' not in name:
        return False
    return name.rsplit('.patch_', 1)[1].isdigit()


def _patch_index(path):
    return int(path.name.rsplit('.patch_', 1)[1])


def _archive_major(path):
    return path.name.split('.patch_', 1)[0]


def extract_upload(upload, work):
    """Return a directory that holds only the patch payloads of the upload."""
    upload = Path(upload)
    if not upload.exists():
        raise ValueError('上传的动画文件不存在')
    destination = work / 'upload'
    destination.mkdir(parents=True, exist_ok=True)
    if upload.is_dir():
        for path in upload.rglob('*'):
            if path.is_file() and _is_patch(path):
                shutil.copy2(path, destination / path.name)
        return destination
    if zipfile.is_zipfile(upload):
        with zipfile.ZipFile(upload) as archive:
            members = [item for item in archive.infolist()
                       if not item.is_dir() and _is_patch(Path(item.filename))]
            if not members:
                raise ValueError('压缩包里没有 .patch_N 动画资源文件')
            for item in members:
                with archive.open(item) as source, (destination / Path(item.filename).name).open('wb') as target:
                    shutil.copyfileobj(source, target)
        return destination
    if _is_patch(upload):
        shutil.copy2(upload, destination / upload.name)
        return destination
    raise ValueError('只接受 .zip 压缩包或 .patch_N 动画资源文件')


def read_upload_animations(directory):
    """Filter the uploaded payload down to its ANIMATION resources."""
    entries = {}
    ignored = 0
    patches = sorted((p for p in directory.iterdir() if p.is_file() and _is_patch(p)),
                     key=lambda p: (_archive_major(p), _patch_index(p)))
    if not patches:
        raise ValueError('上传内容里没有可识别的 patch 动画资源文件')
    for path in patches:
        try:
            archive = TocArchive.parse_parts(path.read_bytes(), load_external_data=False)
        except Exception as error:
            raise ValueError(f'动画资源文件格式不正确：{path.name}（{error}）') from error
        for entry in archive.entries.values():
            if entry.type_id != ANIMATION_TYPE_ID:
                ignored += 1
                continue
            if entry.gpu_data or entry.stream_data:
                raise ValueError(f'动画资源使用了外置数据，当前不支持：{path.name}/{entry.file_id:016x}')
            # Later patch index wins, mirroring the engine's own resolution order.
            entries[entry.file_id] = entry
    if not entries:
        raise ValueError('上传内容里没有任何动画资源（只有其它资源类型）')
    return entries, ignored, [p.name for p in patches]


def load_companion(directory):
    directory = Path(directory)
    meta_path = directory / 'independent-animation.json'
    report_path = directory / 'build-report.json'
    if not meta_path.exists() or not report_path.exists():
        raise ValueError('当前 Mod 不是完整的单骨架动画配套，缺少 independent-animation.json / build-report.json')
    meta = json.loads(meta_path.read_text(encoding='utf-8-sig'))
    report = json.loads(report_path.read_text(encoding='utf-8-sig'))
    if meta.get('contract') != 'independent-animation-extra-fsm-v1':
        raise ValueError('单骨架配套契约不是 independent-animation-extra-fsm-v1，请先更新独立骨架')
    namespace = meta.get('namespace')
    if not isinstance(namespace, str) or not namespace:
        raise ValueError('单骨架配套缺少动画命名空间')
    base_patch = meta.get('extraSkeletonPatch')
    if not isinstance(base_patch, str) or not base_patch:
        raise ValueError('单骨架配套缺少额外骨架 patch 名称')
    if not (directory / base_patch).exists():
        raise ValueError('单骨架配套缺少额外骨架 patch 文件：' + base_patch)
    # The extra-skeleton patch name is the FSM patch; the baked animations live in a
    # sibling index of the same archive. The *base* animation patch is the lowest index
    # that carries animations — an overlay patch we wrote earlier has a higher index and
    # must never be mistaken for the base.
    major = _archive_major(Path(base_patch))
    animation_patches = []
    for path in sorted((p for p in directory.iterdir() if p.is_file() and _is_patch(p)
                        and _archive_major(p) == major), key=_patch_index):
        archive = TocArchive.parse_parts(path.read_bytes(), load_external_data=False)
        if any(entry.type_id == ANIMATION_TYPE_ID for entry in archive.entries.values()):
            animation_patches.append(path.name)
    if not animation_patches:
        raise ValueError('单骨架配套里没有动画 patch')
    animation_patch = animation_patches[0]
    accepted = {}
    for row in report.get('animations') or []:
        try:
            accepted[int(str(row['id']), 16)] = row
        except (KeyError, TypeError, ValueError):
            continue
    if not accepted:
        raise ValueError('单骨架配套报告没有记录已烘培动画 ID，无法按名字匹配骨架')
    return dict(directory=directory, meta=meta, report=report, namespace=namespace,
                base_patch=base_patch, animation_patch=animation_patch,
                archive_major=major, accepted=accepted)


def independent_id(namespace, native_id):
    return hash64(namespace + f'/animations/{native_id:016x}')


def validate_animations(entries, companion, channels):
    """Format + name matching: channel count and ID membership in this rig's table."""
    problems = []
    accepted = companion['accepted']
    bone_hashes = companion['bone_hashes']
    for native_id, entry in sorted(entries.items()):
        try:
            animation = AnimationData.parse(entry.toc_data)
        except Exception as error:
            problems.append(f'{native_id:016x} 动画数据无法解析（{error}）')
            continue
        if len(animation.initial_bone_states) != channels:
            problems.append(f'{native_id:016x} 通道数为 {len(animation.initial_bone_states)}，该骨架需要 {channels}')
            continue
        if animation.hashes and not set(animation.hashes).issubset(bone_hashes):
            problems.append(f'{native_id:016x} 骨骼名字哈希不属于该骨架')
            continue
        if native_id not in accepted:
            problems.append(f'{native_id:016x} 不在该单骨架模型的动画 ID 表中')
    if problems:
        raise ValueError('上传的动画与当前单骨架模型不匹配：' + '；'.join(problems[:8])
                         + (f'；等共 {len(problems)} 项' if len(problems) > 8 else ''))


def bake(namespace, entries, config, unit, bones):
    """Bake each upload on its own clock.

    The full route samples the *normal pack* reference at its dense key times and
    therefore adopts the native clip length. An upload is custom content, so it is
    baked with ``preserve_playback_timing`` and no reference: the clip keeps its own
    duration and control points. The reference is still read to prove the ID exists
    in the accepted pack and that the additive type matches.
    """
    playback = NormalPlaybackReference.bundled()
    rows = []
    total = len(entries)
    try:
        for index, (native_id, entry) in enumerate(sorted(entries.items()), 1):
            started = time.time()
            animation = AnimationData.parse(entry.toc_data)
            try:
                reference = AnimationData.parse(playback.read(native_id))
            except Exception as error:
                raise ValueError(f'{native_id:016x} 缺少正常包播放模板，不能重烘（{error}）') from error
            if reference.is_additive != animation.is_additive:
                raise ValueError(f'{native_id:016x} 与正常包同 ID 动画的叠加类型不同，不能重烘')
            _progress('bake', index - 1, total, f'重烘动画 {index}/{total}')
            modification = modify_animation_with_world_compensation(
                animation, bones, unit, config,
                allow_additive=True, apply_offsets_to_additive=False,
                apply_rotate_multipliers=True, apply_rotation_compensations=False,
                apply_ik_correction=True, preserve_hand_bend_frame=False,
                preserve_source_key_times=True, preserve_unmodified_channels=True,
                source_arm_constraints=True, preserve_playback_timing=True,
                playback_reference=None, stabilize_leg_ik=True)
            baked = bytes(entry.toc_data) if modification.unchanged else animation.to_bytes()
            candidate, metrics = compact_single_animation(baked, expected_channels=len(bones.names))
            parsed = AnimationData.parse(candidate)
            if len(parsed.initial_bone_states) != len(bones.names):
                raise ValueError(f'{native_id:016x} 重烘后通道数发生变化')
            rows.append(dict(nativeId=f'{native_id:016x}', id=f'{independent_id(namespace, native_id):016x}',
                             inputBytes=len(entry.toc_data), bakedBytes=len(baked),
                             outputBytes=len(candidate), additive=bool(metrics['additive']),
                             durationSeconds=round(parsed.animation_length, 3),
                             removedKeysOneBlock=int(metrics['removed_keys_one_block']),
                             unchanged=bool(modification.unchanged),
                             ikEvaluations=int(modification.ik_evaluations),
                             data=bytearray(candidate), seconds=round(time.time() - started, 3)))
            _progress('bake', index, total, f'重烘动画 {index}/{total}')
    finally:
        playback.archive.close()
    return rows


def _base_archive(companion):
    path = companion['directory'] / companion['animation_patch']
    return TocArchive.parse_parts(path.read_bytes(), load_external_data=False)


def write_rewrite(companion, rows, output, stage):
    archive = _base_archive(companion)
    by_id = {int(row['id'], 16): row for row in rows}
    present = {entry.file_id for entry in archive.entries.values()}
    missing = [row['id'] for key, row in by_id.items() if key not in present]
    if missing:
        raise ValueError('基础动画 patch 里找不到要替换的动画 ID：' + '、'.join(missing[:8]))
    target = output / companion['animation_patch']
    stage(f'重写基础动画 patch（{len(archive.entries)} 个资源，替换 {len(by_id)} 个）')
    writer = InlinePatchWriter(archive, target, {ANIMATION_TYPE_ID: len(archive.entries)})
    replaced = 0
    try:
        for entry in archive.entries.values():
            row = by_id.get(entry.file_id)
            if row is not None:
                entry.toc_data = row.pop('data')
                replaced += 1
            writer.append(entry)
        files = list(writer.finish())
    finally:
        writer.close()
    if replaced != len(by_id):
        raise ValueError('基础动画 patch 替换数量不一致')
    return dict(patch=companion['animation_patch'],
                patchIndex=_patch_index(Path(companion['animation_patch'])),
                files=[p.name for p in files], replaced=replaced)


def append_patches(companion):
    """Our own append patches: index above the base animation patch, animations only.

    Anything the original full bake produced is listed in build-report `files`, so it is
    never treated as an append patch. This also finds orphans left by an earlier overlay
    whose note was later replaced by a write-back.
    """
    directory = companion['directory']
    major = companion['archive_major']
    base_index = _patch_index(Path(companion['animation_patch']))
    tracked = {row.get('name') for row in companion['report'].get('files') or []}
    result = []
    for path in sorted((p for p in directory.iterdir() if p.is_file() and _is_patch(p)
                        and _archive_major(p) == major), key=_patch_index):
        if _patch_index(path) <= base_index or path.name in tracked:
            continue
        archive = TocArchive.parse_parts(path.read_bytes(), load_external_data=False)
        if archive.entries and all(entry.type_id == ANIMATION_TYPE_ID for entry in archive.entries.values()):
            result.append(path)
    return result


def write_overlay(companion, rows, output, stage):
    """Write a standalone overlay patch that holds only the replaced animations.

    The overlay is an **independent library entry**, so it lives in its own
    directory and carries its own patch file. The file name is always
    ``<archive>.patch_0``: the deployment planner renumbers patch indexes per
    archive by profile order, so the entry's position in the profile — not the
    file name — decides which index it gets in the game data folder.

    The replaced entries keep the ``unknown1``/``unknown2`` slots of the base
    animation patch. ``unknown1`` is the shared global animation slot: the
    engine looks animations up through it, so a zeroed slot would make the
    replacement unreachable even though the bytes are correct. The write-back
    path preserves them (``InlinePatchWriter`` writes the original entry
    through); this path used to zero them, which made the two modes behave
    differently for no reason.
    """
    major = companion['archive_major']
    name = f'{major}.patch_0'
    base = _base_archive(companion)
    originals = {entry.file_id: entry for entry in base.entries.values()}
    ordered = sorted(rows, key=lambda row: row['id'])
    entries = []
    for row in ordered:
        entry = TocEntry(file_id=int(row['id'], 16), type_id=ANIMATION_TYPE_ID, toc_data=row.pop('data'))
        original = originals.get(entry.file_id)
        if original is not None:
            entry.unknown1 = original.unknown1
            entry.unknown2 = original.unknown2
            entry.unknown3 = original.unknown3
            entry.unknown4 = original.unknown4
        entries.append(entry)
    stage(f'写入高位覆盖 patch：{name}（{len(entries)} 个动画）')
    files = base.write_patch(output / name, entries)
    check = TocArchive.parse_parts(Path(files[0]).read_bytes(), load_external_data=False)
    if {(e.file_id, len(e.toc_data)) for e in check.entries.values()} != \
            {(e.file_id, len(e.toc_data)) for e in entries}:
        raise ValueError('高位覆盖 patch 写入校验失败')
    return dict(patch=name, patchIndex=0, files=[p.name for p in files], replaced=len(entries))


def update_report_files(companion, output, written):
    """Keep the stored companion report honest: the written patch hashes changed."""
    report = companion['report']
    hashes = {}
    for name in written:
        path = output / name
        if path.exists():
            hashes[name] = _sha(path.read_bytes())
    for row in report.get('files') or []:
        if row.get('name') in hashes:
            row['sha256'] = hashes[row['name']]
    (output / 'build-report.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
    return hashes


def run(model_directory, route_model_directory, animation_directory, upload, output,
        mode, game_data, config_path=None):
    from .single_skeleton import (_compose_config, _derive_calibration, _read_standard_config,
                                  _validate_prepared_model, _write_effective_config, model_units)

    if mode not in MODES:
        raise ValueError('不支持的模式：' + str(mode))
    started = time.time()
    output = Path(output)
    if output.exists() and any(output.iterdir()):
        raise ValueError('输出目录必须为空')
    output.mkdir(parents=True, exist_ok=True)
    model_directory = Path(model_directory)
    companion = load_companion(animation_directory)
    _progress('prepare', 0, 0, '校验模型绑定与单骨架动画配套')
    marker = json.loads((model_directory / 'single-skeleton.json').read_text(encoding='utf-8-sig'))
    _validate_prepared_model(model_directory, marker)
    standard = _read_standard_config(config_path)

    work = Path(tempfile.mkdtemp(prefix='hd2-upload-anim-'))
    try:
        entries, ignored, sources = read_upload_animations(extract_upload(upload, work))
        _progress('scan', 1, 1, f'提取到 {len(entries)} 个动画资源')
        store = PackageStore(Path(game_data))
        index = ResourceIndex(store, work / 'resource-index.sqlite3',
                              {UNIT_TYPE_ID, BONE_TYPE_ID, STATE_MACHINE_TYPE_ID, ANIMATION_TYPE_ID})
        try:
            _progress('index', 0, 1, '读取游戏资源索引')
            index.load_or_build(lambda done, total, label: _progress(
                'index', done, total, f'读取游戏资源索引 {done}/{total}') if done % 250 == 0 or done == total else None)
            _, unit_entry = index.resolve(REFERENCE_UNIT, UNIT_TYPE_ID)
            original = UnitData.parse(unit_entry.toc_data)
            _, bones_entry = index.resolve(original.bones_ref, BONE_TYPE_ID)
            bones = BonesData.parse(bones_entry.toc_data)
            certificate = json.loads((model_directory / 'single-hd2-bind.json').read_text(encoding='utf-8-sig'))
            units = list(model_units(model_directory))
            config, deltas = _compose_config(
                _derive_calibration(units, original, bones, certificate), standard, original, bones, units)
            effective = output / 'effective-single-config.toml'
            digest = _write_effective_config(effective, config, deltas)
            config = ModConfig.load(effective)
            companion['bone_hashes'] = set(bones.hashes)
            if digest != companion['report'].get('configSha256'):
                raise ValueError('模型绑定/配置已变化（有效配置哈希不同），请先点「更新独立骨架」再上传动画')
            validate_animations(entries, companion, len(bones.names))
        finally:
            index.close()
            for suffix in ('', '-wal', '-shm'):
                (work / ('resource-index.sqlite3' + suffix)).unlink(missing_ok=True)

        rows = bake(companion['namespace'], entries, config, original, bones)
        # 旧实现把高位覆盖写成基础配套目录里的附加 patch（序号更高）。那种文件现在由
        # 调用方清掉：它会盖住刚写回的基础 patch，也会盖住新的独立配置条目。
        # 名单以实际扫到的为准，备注里的记录只作兜底。
        existing_append = [p.name for p in append_patches(companion)]
        if mode == 'rewrite':
            written = write_rewrite(companion, rows, output, lambda text: _progress('write', 0, 1, text))
            _progress('verify', 0, 1, '校验写出的 patch 与报告哈希')
            hashes = update_report_files(companion, output, written['files'])
        else:
            written = write_overlay(companion, rows, output, lambda text: _progress('write', 0, 1, text))
            # 独立条目是它自己的目录，不改基础配套的任何文件，报告也不用动。
            hashes = {}
        return dict(status='complete', mode=mode, modelDirectory=str(model_directory),
                    routeModelDirectory=str(route_model_directory or model_directory),
                    animationDirectory=str(companion['directory']), namespace=companion['namespace'],
                    uploadSources=sources, uploadedAnimations=len(entries), ignoredResources=ignored,
                    boneCount=len(bones.names), configSha256=digest,
                    patch=written['patch'], patchIndex=written['patchIndex'], files=written['files'],
                    fileSha256=hashes, appendPatches=existing_append,
                    seconds=round(time.time() - started, 2),
                    animations=[{k: v for k, v in row.items() if k != 'data'} for row in rows],
                    independentIds=[row['id'] for row in rows],
                    nativeIds=[row['nativeId'] for row in rows])
    finally:
        shutil.rmtree(work, ignore_errors=True)


def main(argv=None):
    parser = argparse.ArgumentParser(description='Replace or overlay custom single-skeleton animations')
    parser.add_argument('--model-directory', required=True, type=Path)
    parser.add_argument('--route-model-directory', type=Path)
    parser.add_argument('--animation-directory', required=True, type=Path)
    parser.add_argument('--upload', required=True, type=Path)
    parser.add_argument('--output', required=True, type=Path)
    parser.add_argument('--mode', required=True, choices=MODES)
    parser.add_argument('--game-data', required=True, type=Path)
    parser.add_argument('--config', type=Path)
    args = parser.parse_args(argv)
    try:
        report = run(args.model_directory, args.route_model_directory, args.animation_directory,
                     args.upload, args.output, args.mode, args.game_data, args.config)
    except BaseException as error:
        print(json.dumps(dict(status='failed', error=str(error), mode=args.mode), ensure_ascii=False))
        return 1
    print(json.dumps(report, ensure_ascii=False))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
