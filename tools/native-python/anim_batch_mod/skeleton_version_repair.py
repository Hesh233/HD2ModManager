"""Repair pre-version-update animation patches to the current native skeleton order.

A clip carries no bone hashes at all: it stores ``bone_count`` initial states plus
transform tracks addressed by *channel index*.  Before the 2026-12-08 game update the
accepted bake used the old 90-bone legacy base skeleton; the game now drives 91 bones
with ``attach_utility_slot`` (0xdd447410) inserted at channel 22.  Point-for-point
copying therefore puts every channel after 8 on the wrong bone.

This module converts a patch that was baked in the legacy 90-channel order into the
native 91-channel order by looking each old channel up in a shipped hash map.  The new
bone is filled from the native import format: a complete uncompressed float initial
state, plus constant position/rotation keys at every sampled frame for normal clips,
and the additive zero-basis (no keys) for additive clips.  All other entries, timings,
events and resource metadata are preserved byte-for-byte where possible.
"""
from __future__ import annotations

import argparse
import copy
import json
import shutil
import sys
import tempfile
import time
import zipfile
from pathlib import Path

from .archive import InlinePatchWriter, TocArchive
from .constants import ANIMATION_TYPE_ID
from .formats import AnimationBoneState, AnimationData, AnimationEntry

MAP_NAME = "skeleton-version-map.json"
MAP_CONTRACT = "skeleton-version-map-v1"
SKIP_SUFFIXES = (".gpu_resources", ".stream")


def _progress(phase, done, total, message):
    text = str(message).replace("\r", " ").replace("\n", " ").strip()
    print(f"#progress {phase} {done} {total} {text}", file=sys.stderr, flush=True)


def _is_patch(path):
    name = path.name
    if name.endswith(SKIP_SUFFIXES) or ".patch_" not in name:
        return False
    return name.rsplit(".patch_", 1)[1].isdigit()


def _patch_index(path):
    return int(path.name.rsplit(".patch_", 1)[1])


def _archive_major(path):
    return path.name.split(".patch_", 1)[0]


def extract_patches(source, work):
    """Return a directory holding only the patch payloads of the repair target."""
    source = Path(source)
    if not source.exists():
        raise ValueError("要修复的动画文件不存在")
    destination = work / "input"
    destination.mkdir(parents=True, exist_ok=True)
    if source.is_dir():
        for path in source.rglob("*"):
            if path.is_file() and _is_patch(path):
                shutil.copy2(path, destination / path.name)
    elif zipfile.is_zipfile(source):
        with zipfile.ZipFile(source) as archive:
            members = [item for item in archive.infolist()
                       if not item.is_dir() and _is_patch(Path(item.filename))]
            if not members:
                raise ValueError("压缩包里没有 .patch_N 动画资源文件")
            for item in members:
                with archive.open(item) as reader, (destination / Path(item.filename).name).open("wb") as writer:
                    shutil.copyfileobj(reader, writer)
    elif _is_patch(source):
        shutil.copy2(source, destination / source.name)
    else:
        raise ValueError("只接受动画 patch 文件、包含 patch 的目录或压缩包")
    patches = sorted((p for p in destination.iterdir() if p.is_file() and _is_patch(p)),
                     key=lambda p: (_archive_major(p), _patch_index(p)))
    if not patches:
        raise ValueError("没有找到可修复的 .patch_N 文件")
    return patches


def load_map(path):
    path = Path(path)
    if not path.is_file():
        raise ValueError(f"缺少骨架版本映射表：{path.name}")
    try:
        doc = json.loads(path.read_text(encoding="utf-8-sig"))
    except (ValueError, OSError) as error:
        raise ValueError(f"骨架版本映射表无法解析：{error}") from error
    if not isinstance(doc, dict) or doc.get("contract") != MAP_CONTRACT:
        raise ValueError(f"骨架版本映射表契约不受支持（需要 {MAP_CONTRACT}）")
    source, target = doc.get("source"), doc.get("target")
    if not isinstance(source, dict) or not isinstance(target, dict):
        raise ValueError("骨架版本映射表缺少 source / target")
    src_hashes, dst_hashes = source.get("hashes"), target.get("hashes")
    if not isinstance(src_hashes, list) or not isinstance(dst_hashes, list):
        raise ValueError("骨架版本映射表缺少骨表 hash")
    try:
        src_hashes = [int(text, 16) for text in src_hashes]
        dst_hashes = [int(text, 16) for text in dst_hashes]
    except (TypeError, ValueError) as error:
        raise ValueError(f"骨架版本映射表的 hash 不是十六进制字符串：{error}") from error
    if len(src_hashes) != len(set(src_hashes)) or len(dst_hashes) != len(set(dst_hashes)):
        raise ValueError("骨架版本映射表里有重复 hash")
    added = doc.get("addedBones")
    if not isinstance(added, list) or len(added) != len(dst_hashes) - len(src_hashes):
        raise ValueError("骨架版本映射表的 addedBones 与目标骨表增量不一致")
    for row in added:
        if not isinstance(row, dict) or not isinstance(row.get("normalInitialState"), dict) \
                or not isinstance(row.get("additiveInitialState"), dict):
            raise ValueError("骨架版本映射表的 addedBones 缺少初始姿态")
        try:
            row["hashValue"] = int(str(row["hash"]), 16)
        except (KeyError, TypeError, ValueError) as error:
            raise ValueError("骨架版本映射表的 addedBones hash 不合法") from error
    return dict(document=doc, src=src_hashes, dst=dst_hashes, added=added)


def _state_from_mapping(row, additive, flags):
    values = row["additiveInitialState"] if additive else row["normalInitialState"]
    try:
        position = [float(v) for v in values["position"]]
        rotation = [float(v) for v in values["rotation"]]
        scale = [float(v) for v in values["scale"]]
    except (KeyError, TypeError, ValueError) as error:
        raise ValueError(f"新骨 {row.get('name', '?')} 的初始姿态不合法：{error}") from error
    if len(position) != 3 or len(rotation) != 4 or len(scale) != 3:
        raise ValueError(f"新骨 {row.get('name', '?')} 的初始姿态维度不对")
    return AnimationBoneState(position=position, rotation=rotation, scale=scale,
                              compress_position=flags[0], compress_rotation=flags[1],
                              compress_scale=flags[2])


def _gate_clip(clip, channels):
    """Format gate: only the dense float encoding this repair understands is accepted."""
    if not clip.initial_bone_states:
        raise ValueError("动画没有初始姿态")
    if len(clip.initial_bone_states) != channels:
        return "already" if channels == 91 else "mismatch"
    unsupported = []
    for state in clip.initial_bone_states:
        if state.compress_position or state.compress_rotation or state.compress_scale:
            unsupported.append("compressed initial pose")
            break
    subtypes = {(entry.type, entry.subtype) for entry in clip.entries}
    for entry in clip.entries:
        if entry.type == 0 and entry.subtype == 3:
            continue
        if entry.is_position or entry.is_rotation:
            if entry.type != 0 or entry.subtype not in (4, 5):
                unsupported.append(f"compressed key type={entry.type} subtype={entry.subtype}")
                break
        elif entry.is_scale:
            unsupported.append("scale key")
            break
        elif entry.type != 0 or entry.subtype != 2:
            unsupported.append(f"unknown key type={entry.type} subtype={entry.subtype}")
            break
    if unsupported:
        raise ValueError("动画编码不受支持：" + unsupported[0] + "（只允许 float 初态 + subtype 4/5 浮点关键帧）")
    if not subtypes:
        raise ValueError("动画没有任何关键帧，无法推导新骨采样时刻")
    return "source" if channels == 90 else ("already" if channels == 91 else "mismatch")


def _remap_clip(clip, mapping, new_indices):
    src_hashes = mapping["src"]
    dst_hashes = mapping["dst"]
    src_positions = {value: index for index, value in enumerate(src_hashes)}
    dst_positions = {value: index for index, value in enumerate(dst_hashes)}
    old_to_new = {}
    for old_index, value in enumerate(src_hashes):
        new_index = dst_positions.get(value)
        if new_index is None:
            raise ValueError(f"旧骨架骨 {value:016x} 不在当前游戏骨表里，无法修复")
        old_to_new[old_index] = new_index
    if len(set(old_to_new.values())) != len(src_hashes):
        raise ValueError("骨架版本映射表存在一对多通道，无法修复")

    additive = clip.is_additive
    flags = (clip.initial_bone_states[0].compress_position,
             clip.initial_bone_states[0].compress_rotation,
             clip.initial_bone_states[0].compress_scale)
    states = [None] * len(dst_hashes)
    for old_index, new_index in old_to_new.items():
        states[new_index] = copy.deepcopy(clip.initial_bone_states[old_index])
    for row in mapping["added"]:
        index = dst_positions[row["hashValue"]]
        states[index] = _state_from_mapping(row, additive, flags)
        new_indices[index] = row
    if any(state is None for state in states):
        raise ValueError("骨架版本映射表没有覆盖全部目标通道")

    entries = []
    for entry in clip.entries:
        if entry.type == 0 and entry.subtype == 3:
            entries.append(entry)
            continue
        if entry.is_position or entry.is_rotation or entry.is_scale:
            if entry.bone not in old_to_new:
                raise ValueError(f"关键帧引用了越界通道 {entry.bone}（源骨架 90 通道）")
            entry.bone = old_to_new[entry.bone]
        entries.append(entry)

    added_keys = 0
    if not additive:
        times = sorted({round(entry.time, 3) for entry in entries
                        if entry.is_position or entry.is_rotation})
        for index, row in new_indices.items():
            state = states[index]
            for subtype, values in ((4, state.position), (5, state.rotation)):
                for stamp in times:
                    entries.append(AnimationEntry(type=0, subtype=subtype, bone=index,
                                                  time=stamp, data2=list(values)))
                    added_keys += 1
    # Stable sort keeps each existing frame's order untouched; the new keys land at
    # the end of their own frame, matching the dense 30 fps import grid.
    entries.sort(key=lambda entry: entry.time)
    clip.initial_bone_states = states
    clip.entries = entries
    return added_keys


def repair_patch(path, output, mapping, stage):
    source = TocArchive.parse_parts(path.read_bytes(), b"", b"", load_external_data=False)
    animations = source.entries_of_type(ANIMATION_TYPE_ID)
    if not animations:
        raise ValueError(f"{path.name} 里没有动画资源")
    clips = []
    for entry in animations:
        if entry.gpu_data or entry.stream_data:
            raise ValueError(f"动画资源使用了外置数据，当前不支持：{path.name}/{entry.file_id:016x}")
        try:
            clips.append((entry, AnimationData.parse(entry.toc_data)))
        except Exception as error:
            raise ValueError(f"动画解析失败：{path.name}/{entry.file_id:016x}（{error}）") from error
    channels = {len(clip.initial_bone_states) for _, clip in clips}
    if len(channels) != 1:
        raise ValueError(f"{path.name} 内动画通道数不一致：{sorted(channels)}")
    channel_count = next(iter(channels))
    if channel_count not in (90, 91):
        raise ValueError(f"动画通道数 {channel_count} 不符合修复条件（需要 90 或 91）")
    stage(f"校验 {path.name}：{len(clips)} 条动画，{channel_count} 通道")

    rows = []
    changed = False
    for entry, clip in clips:
        kind = _gate_clip(clip, channel_count)
        if kind == "mismatch":
            raise ValueError(f"动画 {entry.file_id:016x} 的通道数 {channel_count} 无法判定骨架版本")
        input_keys = len(clip.entries)
        added_keys = 0
        if kind == "source":
            new_indices = {}
            added_keys = _remap_clip(clip, mapping, new_indices)
            entry.toc_data = clip.to_bytes()
            changed = True
        rows.append(dict(id=f"{entry.file_id:016x}", inputChannels=channel_count,
                         outputChannels=len(clip.initial_bone_states),
                         inputKeys=input_keys, addedKeys=added_keys,
                         finalKeys=len(clip.entries), additive=clip.is_additive,
                         unchanged=kind == "already"))

    target = output / path.name
    writer = InlinePatchWriter(source, target, {ANIMATION_TYPE_ID: len(source.entries)})
    try:
        for entry in source.entries.values():
            writer.append(entry)
        files = list(writer.finish())
    finally:
        writer.close()
    check = TocArchive.parse_parts(target.read_bytes(), b"", b"", load_external_data=False)
    if {(e.file_id, len(e.toc_data)) for e in check.entries.values()} != \
            {(e.file_id, len(e.toc_data)) for e in source.entries.values()}:
        raise ValueError(f"写出补丁校验失败：{path.name}")
    return dict(patch=path.name, patchIndex=_patch_index(path), files=[p.name for p in files],
                animations=rows, changed=changed, channelCount=channel_count)


def run(source, output, game_data=None, map_path=None):
    started = time.time()
    output = Path(output)
    if output.exists() and any(output.iterdir()):
        raise ValueError("输出目录必须为空")
    output.mkdir(parents=True, exist_ok=True)
    # The map is shipped inside the bundle; --map only exists for offline verification.
    mapping_path = Path(map_path) if map_path else Path(__file__).resolve().parent / MAP_NAME
    mapping = load_map(mapping_path)
    work = Path(tempfile.mkdtemp(prefix="hd2-skeleton-repair-"))
    try:
        patches = extract_patches(source, work)
        stage = lambda text: _progress("repair", 0, len(patches), text)
        results = []
        for index, patch in enumerate(patches, 1):
            stage(f"修复 {index}/{len(patches)}：{patch.name}")
            results.append(repair_patch(patch, output, mapping, stage))
        files = []
        for row in results:
            for name in row["files"]:
                if name not in files:
                    files.append(name)
        animations = [row for result in results for row in result["animations"]]
        return dict(status="complete", contract=MAP_CONTRACT,
                    mapRevision=mapping["document"].get("revision"),
                    source=str(Path(source)), patches=results, files=files,
                    animations=animations,
                    changed=any(row["changed"] for row in results),
                    animationCount=len(animations),
                    seconds=round(time.time() - started, 2))
    finally:
        shutil.rmtree(work, ignore_errors=True)


def main(argv=None):
    parser = argparse.ArgumentParser(description="Repair legacy 90-channel animation patches to native 91 channels")
    parser.add_argument("--animation-directory", required=True, type=Path,
                        help="动画 patch、含 patch 的目录或 zip")
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--game-data", type=Path, help="保留参数：当前实现使用随包骨架版本映射表")
    parser.add_argument("--map", type=Path, help="覆盖随包的骨架版本映射表（离线校验用）")
    args = parser.parse_args(argv)
    try:
        report = run(args.animation_directory, args.output, args.game_data, args.map)
    except BaseException as error:
        print(json.dumps(dict(status="failed", error=str(error)), ensure_ascii=False))
        return 1
    print(json.dumps(report, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
