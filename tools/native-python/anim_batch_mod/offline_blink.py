"""Build an offline eyelid companion from MDL deltas or a Studio shape key."""
from __future__ import annotations

import argparse
from base64 import b64decode
from dataclasses import replace
from fractions import Fraction
from hashlib import sha256
import json
import math
import multiprocessing as mp
import os
from pathlib import Path
import random
import re
from shutil import copyfileobj
import struct
import sys
from tempfile import TemporaryDirectory
from time import monotonic

from .archive import PackageStore, TocArchive, TocEntry
from .binary import BinaryWriter
from .constants import ANIMATION_TYPE_ID, BASE_ARCHIVE_ID, BONE_TYPE_ID, STATE_MACHINE_TYPE_ID, UNIT_TYPE_ID
from .formats import AnimationBoneState, AnimationData, AnimationEntry, BonesData, UnitData
from .independent_animation import animation_slots, clone_machine, hash64

PATCH = f'{BASE_ARCHIVE_ID}.patch_0'
RECIPES = Path(__file__).resolve().parent / 'blink-recipes'
RECIPE_SCHEMA = 'hd2-offline-blink-recipe-v1'
# Shared blink helper channels and stock donors. The bundled R2 skin map is optional.
BLINK_DONOR_RECIPE = '6a624462f81aa8848f5cd27d08d0a4c6c2e1b643295772b8a7d68bb8208bab59'
FPS = 60
WORKERS = 12
BLINK_FRAMES = 12
AXES = ((1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1))
MDL_MAP_SCHEMA = 'hd2-mdl-blink-map-v1'
# Layout belongs to the certified head, not the Source file format.
MDL_VERTEX_STRIDE = 44
MDL_SKIN = struct.Struct('<4e4B')
MDL_HEAD_PALETTE = 5
MDL_HELPER_PALETTE = 13


def require(ok, message):
    if not ok:
        raise ValueError(message)


def digest(raw):
    return sha256(raw).hexdigest()


def read_json(path):
    doc = json.loads(path.read_text(encoding='utf-8-sig'))
    require(isinstance(doc, dict), f'Expected a JSON object: {path}')
    return doc


def load_recipe(source_sha):
    require(re.fullmatch(r'[0-9a-fA-F]{64}', source_sha), 'Source SHA must be 64 hexadecimal digits')
    recipes = [read_json(path) for path in sorted(RECIPES.glob('*.json'))]
    matches = [doc for doc in recipes if doc.get('sourceVpkSha256') == source_sha.lower()]
    require(matches, f'No certified blink recipe for source VPK SHA-256 {source_sha}')
    require(len(matches) == 1 and matches[0].get('schema') == RECIPE_SCHEMA,
            'Ambiguous or unsupported blink recipe')
    return matches[0]


def file_id(value):
    require(isinstance(value, str) and re.fullmatch(r'[0-9a-fA-F]{16}', value), f'Invalid resource ID: {value!r}')
    return int(value, 16)


def read_archive(path):
    toc = path.read_bytes()
    stream = path.with_name(path.name + '.stream')
    archive = TocArchive.parse_parts(toc, path.with_name(path.name + '.gpu_resources').read_bytes(),
                                     stream.read_bytes() if stream.exists() else b'')
    require(len(archive.entries) == struct.unpack_from('<I', toc, 8)[0], f'Duplicate resource keys in {path}')
    return archive


def unit_rows(directory):
    path = directory / 'sections.json'
    doc = read_json(path)
    require(doc.get('schema') == 'hd2mod.section-map/3', f'Unsupported section map: {path}')
    rows = {file_id(row['fileId']): row for row in doc['units']}
    require(len(rows) == len(doc['units']), f'Duplicate Unit IDs in {path}')
    return rows


def fingerprints(row):
    return [section['fingerprint'] for section in row['sections']]


def own_head_is_merged(overwrite, source):
    # Own-model merge changes the effective wardrobe registry, not the Unit or section map.
    registry = overwrite / 'custom-model.json'
    if not registry.exists():
        return False
    head = [row for row in read_json(registry)['pieces'] if file_id(row['unit']) == source and row.get('enabled') is True]
    require(len(head) == 1, 'Own-model registry does not identify one enabled head route')
    slot = (head[0]['slot'], head[0]['pieceType'], head[0].get('movedFrom'))
    merged = slot[0] == 2 and slot[2] == 'slot0/layer0'
    require(slot == (0, 0, None) or merged, 'Unexpected own-model head route')
    return merged


def neutral_toc(entry, spec):
    return (entry is not None and len(entry.toc_data) == spec['tocSize']
            and digest(entry.toc_data) == spec['tocSha256'])


def require_neutral(entry, spec, label):
    require(neutral_toc(entry, spec) and len(entry.gpu_data) == spec['gpuSize']
            and digest(entry.gpu_data) == spec['gpuSha256'] and not entry.stream_data,
            f'{label} does not match the certified neutral head TOC/GPU/stream payload')


def compiled_head_route(model_payload, model_root):
    """The patch that actually wins at deployment, not always the rekey Overwrite layer.

    Native-first single-skeleton targets deploy the sectional payload (the directory
    containing single-hd2-bind.json); the rekey Overwrite layer is only an import-time
    artifact and is excluded from that deployment. Baking blink against Overwrite binds
    it to a dead Unit, so the neutral head winner never appears in the apply plan.
    """
    return model_payload if (model_payload / 'single-hd2-bind.json').is_file() else model_root / 'Overwrite'


def find_heads(model_payload, model_root, mode, recipe, *, expected_source=None):
    spec = recipe['neutral']
    rows = unit_rows(model_payload)
    sources = [rid for rid, row in rows.items()
               if row.get('slot') == 'Helmet' and fingerprints(row) == spec['sectionFingerprints']]
    require(len(sources) == 1, 'Source section map does not identify exactly one certified Helmet')
    source, = sources
    require(expected_source is None or source == expected_source,
            'Studio section map does not identify its certified source Helmet Unit')
    source_archive = read_archive(model_payload / PATCH)
    require_neutral(source_archive.get_entry(source, UNIT_TYPE_ID), spec, 'Source Helmet')

    compiled = compiled_head_route(model_payload, model_root)
    rows = unit_rows(compiled)
    archive = read_archive(compiled / PATCH)
    candidates = {}
    for rid, row in rows.items():
        source_unit = file_id(row['sourceUnit']) if row.get('sourceUnit') else rid
        if source_unit == source:
            candidates[rid] = row
    require(candidates and all(fingerprints(row) == spec['sectionFingerprints'] for row in candidates.values()),
            'Compiled head route is missing, hidden or no longer has the certified sections')
    actual = [archive.get_entry(rid, UNIT_TYPE_ID) for rid in sorted(candidates)]
    for rid, entry in zip(sorted(candidates), actual):
        require_neutral(entry, spec, f'Compiled head {rid:016x}')
    require({e.file_id for e in archive.entries_of_type(UNIT_TYPE_ID) if neutral_toc(e, spec)} == set(candidates),
            f'Compiled head route does not account for all certified head Units in {compiled.name}')

    slots = {row['slot'] for row in candidates.values()}
    if set(candidates) == {source}:
        require(slots == {'Helmet'} and own_head_is_merged(compiled, source) == (mode == 'merged'),
                f'Compiled own-model head route does not match --head-merge {mode}')
    else:
        # SectionalCompiler chooses the target torso layer (AC-1 uses Undergarment).
        expected_slot = 'Torso' if mode == 'merged' else 'Helmet'
        require(source not in candidates and slots == {expected_slot},
                f'Compiled rekeyed head route does not match --head-merge {mode}')
    return archive, actual


def apply_toc_recipe(original, ops, expected_size):
    """Emit source spans [offset, length] and literal hex, in output order."""
    output = bytearray()
    for op in ops:
        if isinstance(op, str):
            output.extend(bytes.fromhex(op))
        else:
            start, size = op
            require(0 <= start < start + size <= len(original), 'TOC recipe source span out of bounds')
            output.extend(original[start:start + size])
        require(len(output) <= expected_size, 'TOC recipe exceeds its certified size')
    require(len(output) == expected_size, 'TOC recipe is short')
    return output


def mdl_map_matches(recipe, expression):
    mapping = recipe.get('mdlMap', {})
    return (mapping.get('schema') == MDL_MAP_SCHEMA and bool(mapping.get('lods'))
            and mapping.get('mdlPath') == expression.path and mapping.get('mdlSha256') == expression.mdl_sha
            and mapping.get('sourceDeltaSha256') == expression.report()['sourceDeltaSha256'])


def resolve_mdl_recipe(expression):
    recipe = load_recipe(expression.source_sha)
    require(mdl_map_matches(recipe, expression), 'Computed MDL blink differs from the reference map')
    return recipe


def probe_vpk(path):
    from . import mdl_blink
    try:
        expression = mdl_blink.read_vpk(path)
    except (ValueError, OSError, RecursionError, OverflowError, struct.error) as error:
        return dict(status='unreadable', reason=str(error))
    if expression is None:
        return dict(status='no-blink')
    return dict(expression.report(), sourceVpkSha256=expression.source_sha, status='ready', binding='mdl-eyelid')


def bind_mdl_skin(head, recipe, expression):
    """Use the certified vertex correspondence; all weights come from this MDL."""
    require_neutral(head, recipe['neutral'], 'Compiled MDL Helmet')
    mapping = recipe['mdlMap']
    mesh = tuple(mapping['faceMesh'])
    require(all(index[:3] == mesh for index in expression.deltas), 'MDL deltas leave the certified face mesh')
    amplitude = recipe['binding']['amplitude']
    original = head.gpu_data
    output = bytearray(original)
    edited = set()
    correspondence = tuple(struct.iter_unpack('<HH', b64decode(mapping['mapLe16x2'], validate=True)))
    for lod in mapping['lods']:
        linear = lod['sourceToHead']
        count = 0
        for target, source in correspondence:
            delta = expression.deltas.get((*mesh, source))
            if delta is None:
                continue
            local = tuple(sum(delta[j] * linear[j][k] for j in range(3)) for k in range(3))
            if math.hypot(*local) < 1e-5:
                continue
            offset = lod['start'] + target * MDL_VERTEX_STRIDE + 32
            require(offset not in edited and 0 <= offset <= len(original) - MDL_SKIN.size
                    and MDL_SKIN.unpack_from(original, offset) == (1, 0, 0, 0, MDL_HEAD_PALETTE, 0, 0, 0),
                    'MDL eyelid mapped outside a unique pure-head skin slot')
            moves = [(k, v) for k, v in enumerate(local) if abs(v) >= 1e-8]
            palette = [MDL_HELPER_PALETTE + 2 * k + int(v < 0) for k, v in moves]
            # Match the accepted R2 encoding: FP16 round, then snap to a 2^-11 grid.
            quanta = [round(struct.unpack('<e', struct.pack('<e', abs(v) / amplitude))[0] * 2048) for _, v in moves]
            remain = 2048 - sum(quanta)
            require(0 < remain < 2048, 'MDL eyelid exceeds the certified helper amplitude')
            trailing = [0] * (3 - len(moves))
            MDL_SKIN.pack_into(output, offset, *(q / 2048 for q in quanta + [remain] + trailing),
                               *(palette + [MDL_HEAD_PALETTE] + trailing))
            edited.add(offset)
            count += 1
        require(count == lod['edits'], 'MDL eyelid coverage differs from the certified LOD mapping')
    return output


def raw_transform_spans(raw, count, prefix):
    """Raw local/world binds, packed parent records, and bone-name hashes."""
    start = struct.unpack_from('<I', raw, 52)[0] + 16
    result = []
    for stride in (64, 64, 4, 4):
        require(start + count * stride <= len(raw), 'Unit transform arrays are truncated')
        result.append(raw[start:start + prefix * stride])
        start += count * stride
    return result


def bind_head(entry, recipe, resources, *, gpu):
    neutral, binding = recipe['neutral'], recipe['binding']
    toc = apply_toc_recipe(entry.toc_data, binding['tocCopyAdd'], binding['tocSize'])
    require(digest(toc) == binding['tocSha256'] and digest(gpu) == binding['gpuSha256'],
            'Reconstructed head does not match the certified blink binding')
    before = UnitData.parse(entry.toc_data)
    after = UnitData.parse(toc)
    original_count = neutral['nodeCount']
    helpers = recipe['helpers']['hashes']
    count = original_count + len(helpers)
    require(len(before.parents) == original_count and not (before.bones_ref or before.state_machine_ref)
            and len(after.parents) == count and not set(helpers).intersection(before.name_hashes)
            and after.parents == before.parents + [recipe['helpers']['parentIndex']] * len(helpers)
            and after.name_hashes == before.name_hashes + helpers
            and raw_transform_spans(entry.toc_data, original_count, original_count) == raw_transform_spans(toc, count, original_count),
            'Head binding changed the original transform or hierarchy')
    # The recipe first reproduces the accepted TOC exactly. Only rekey its two animator references.
    require((after.bones_ref, after.state_machine_ref) == tuple(file_id(binding[k]) for k in ('bones', 'machine')),
            'Certified binding has different animator links')
    struct.pack_into('<Q', toc, 8, resources['bones'])
    struct.pack_into('<Q', toc, 32, resources['machine'])
    return replace(entry, toc_data=toc, gpu_data=gpu), dict(
        fileId=f'{entry.file_id:016x}', originalTocSha256=neutral['tocSha256'], originalGpuSha256=neutral['gpuSha256'],
        blinkTocSha256=digest(toc), blinkGpuSha256=binding['gpuSha256'], count=count)


def stock_candidates(spec):
    """Archives that may carry one certified donor after a game data update."""
    names = [spec.get('archive'), *(spec.get('archives') or ())]
    return list(dict.fromkeys(f'{file_id(name):016x}' for name in names if name))


def helper_bones_payload(bones_toc, recipe):
    """The only stock Bones bytes the blink binding actually certifies."""
    names, hashes = (recipe['helpers'][field] for field in ('names', 'hashes'))
    n = len(AXES)
    require(len(names) == len(hashes) == len(set(names)) == len(set(hashes)) == n,
            'Blink recipe does not describe six distinct helper channels')
    lods = struct.unpack_from('<II', bones_toc)[1]
    require(1 <= lods <= 10, 'Unsupported stock Bones LOD header')
    payload = (struct.pack('<II', n, lods) + bones_toc[8:8 + 4 * lods]
               + struct.pack(f'<{n}I', *hashes) + struct.pack(f'<{lods}I', *([n] * lods))
               + b'\x00'.join(name.encode('utf-8') for name in names) + b'\x00')
    return payload, lods


def stock_resource(store, spec, type_id, accept=None):
    """Resolve a donor by resource identity, never by its archive-local offset.

    `entryFields[0]` (unknown1) is the entry offset inside one archive and changes
    when the same resource is republished in another package by a game update.
    Only the stable entry metadata and the certified payload are identity.
    """
    rid = file_id(spec['id'])
    meta = tuple(spec['entryFields'][1:])
    attempts = []
    for package in stock_candidates(spec):
        if not store.has_package(package):
            attempts.append(f'{package}: absent')
            continue
        try:
            entry = TocArchive.load_toc_only(store, package).get_entry(rid, type_id)
        except Exception as error:  # a candidate can exist but be unreadable in this game version
            attempts.append(f'{package}: {type(error).__name__}')
            continue
        if entry is None:
            attempts.append(f'{package}: no entry')
            continue
        if (entry.unknown2, entry.unknown3, entry.unknown4) != meta:
            attempts.append(f'{package}: entry metadata differs')
            continue
        if accept is not None and not accept(entry):
            attempts.append(f'{package}: certified payload differs')
            continue
        return entry
    detail = '; '.join(attempts)
    raise ValueError(f'Stock blink donor {"/".join(stock_candidates(spec))}/{spec["id"]} '
                     f'is missing or differs from the certified game data ({detail})')


def make_dependencies(game_data, recipe, resources):
    store = PackageStore(game_data)
    stock = recipe['stock']

    def bones_match(entry):
        try:
            payload, _ = helper_bones_payload(entry.toc_data, recipe)
        except (ValueError, struct.error):
            return False
        return digest(payload) == stock['bones']['boundTocSha256']

    def machine_match(entry):
        return digest(entry.toc_data) == stock['machine']['tocSha256']

    bones = stock_resource(store, stock['bones'], BONE_TYPE_ID, accept=bones_match)
    machine = stock_resource(store, stock['machine'], STATE_MACHINE_TYPE_ID, accept=machine_match)
    payload, lods = helper_bones_payload(bones.toc_data, recipe)
    require(BonesData.parse(payload) == BonesData(*(recipe['helpers'][field] for field in ('names', 'hashes')))
            and digest(payload) == stock['bones']['boundTocSha256'], 'Helper Bones fail certified readback')

    donor_clip = file_id(stock['machine']['clip'])
    slots = animation_slots(machine.toc_data)
    require(len(slots) == 1 and struct.unpack_from('<I', machine.toc_data, 4)[0] == 1
            and struct.unpack_from('<Q', machine.toc_data, slots[0])[0] == donor_clip,
            'Stock donor is not the certified single-layer, single-clip FSM')
    machine_payload, _ = clone_machine(machine.toc_data, {donor_clip: resources['animation']})
    require(animation_slots(machine_payload) == slots
            and struct.unpack_from('<Q', machine_payload, slots[0])[0] == resources['animation'],
            'Blink FSM failed readback')
    return [replace(bones, file_id=resources['bones'], toc_data=bytearray(payload)),
            replace(machine, file_id=resources['machine'], toc_data=bytearray(machine_payload))]


def make_schedule(interval, seed):
    pair = re.fullmatch(r'\s*(\d+(?:\.\d+)?|\.\d+)\s*-\s*(\d+(?:\.\d+)?|\.\d+)\s*', interval)
    require(pair, 'Blink interval must be a min-max range, e.g. 4-6')
    lo, hi = map(Fraction, pair.groups())
    require(Fraction(1, 4) <= lo <= hi <= 60, 'Blink interval must satisfy 0.25 <= min <= max <= 60 seconds')
    low_frame, high_frame = math.ceil(lo * FPS), math.floor(hi * FPS)
    require(low_frame <= high_frame, 'Blink interval contains no 60 FPS sample')
    rng = random.Random(seed)
    gaps = [rng.randint(low_frame, high_frame) for _ in range(WORKERS)]
    # Start in the final circular gap without splitting a blink across the loop seam.
    latest_start = gaps[-1] - BLINK_FRAMES
    onsets = [rng.randint(min(low_frame, latest_start), latest_start)]
    for gap in gaps[:-1]:
        onsets.append(onsets[-1] + gap)
    return gaps, onsets, sum(gaps)


def phase(offset):
    if offset <= 4:
        t = offset / 4
        return t * t * (3 - 2 * t)
    t = (offset - 5) / 6
    return 1 - t * t * (3 - 2 * t)


def keys(first, amplitude, weights):
    for frame, weight in enumerate(weights, start=first):
        for channel, axis in enumerate(AXES):
            yield AnimationEntry(type=0, subtype=4, bone=channel, time=frame * 1000 / FPS,
                                 data2=[coordinate * weight * amplitude for coordinate in axis])


def blink_keys(onset, amplitude):
    return keys(onset, amplitude, map(phase, range(BLINK_FRAMES)))


def encode_keys(entries):
    writer = BinaryWriter()
    for key in entries:
        key.write(writer)
    return bytes(writer.data)


def encode_worker(conn, onset, amplitude):
    with conn:
        conn.send_bytes(encode_keys(blink_keys(onset, amplitude)))


def neutral_states():
    return [AnimationBoneState(compress_position=False, compress_rotation=False, compress_scale=False)
            for _ in AXES]


def bake_clip(onsets, duration, amplitude):
    require(len(onsets) == WORKERS and math.isfinite(amplitude) and amplitude > 0,
            'Invalid blink key partition or amplitude')
    ctx = mp.get_context('spawn')
    workers, slices = [], []
    deadline = monotonic() + 60
    try:
        for onset in onsets:
            reader, writer = ctx.Pipe(duplex=False)
            process = ctx.Process(target=encode_worker, args=(writer, onset, amplitude))
            try:
                process.start()
            except BaseException:
                reader.close()
                raise
            finally:
                writer.close()
            workers.append((process, reader))
        for process, reader in workers:
            if not reader.poll(max(0.0, deadline - monotonic())):
                raise RuntimeError(f'Blink encoder {process.pid} timed out')
            slices.append(reader.recv_bytes())
            process.join(max(0.0, deadline - monotonic()))
            require(process.exitcode == 0, f'Blink encoder {process.pid} failed')
        pids = [process.pid for process, _ in workers]
        require(len(set(pids)) == WORKERS, 'Expected twelve fresh blink workers')
    finally:
        for process, reader in workers:
            reader.close()
            if process.is_alive():
                process.terminate()
                process.join()
            process.close()

    # The game's animation codec stores two copies with different size fields.
    seed = AnimationData(initial_bone_states=neutral_states(), animation_length=duration / FPS, unk2=1).to_bytes()
    size = len(seed) // 2 - 4
    require(seed[size-2:size+4] == b'\x03\x00' + struct.pack('<I', size), 'Invalid keyless clip template')
    block = bytearray(seed[:size-2] + encode_keys(keys(0, amplitude, [0.0])) + b''.join(slices)
                      + encode_keys(keys(duration, amplitude, [0.0])) + b'\x03\x00')
    struct.pack_into('<I', block, 12, 2 * len(block) + 8)
    duplicate = bytearray(block)
    struct.pack_into('<I', duplicate, 12, 0)
    boundary = struct.pack('<I', len(block))
    return block + boundary + duplicate + boundary, pids


def f32(value):
    return struct.unpack('<f', struct.pack('<f', value))[0]


def validate_clip(raw, onsets, duration, amplitude):
    size = len(raw) // 2 - 4
    require(size > 64 and len(raw) % 2 == 0 and raw[size:size+4] == raw[-4:] == struct.pack('<I', size),
            'Blink clip has inconsistent duplicate-block sizes')
    first, second = raw[:size], raw[size+4:-4]
    require(first[12:16] == struct.pack('<I', len(raw)) and second[12:16] == bytes(4)
            and first[:12]+first[16:] == second[:12]+second[16:], 'Blink clip duplicate blocks differ')
    clip = AnimationData.parse(first)
    require(not clip.is_additive and clip.unk2 == 1 and clip.animation_length == f32(duration / FPS)
            and clip.initial_bone_states == neutral_states(), 'Blink clip has an invalid bind or duration')
    expected = list(keys(0, amplitude, [0.0]))
    for start in onsets:
        expected.extend(blink_keys(start, amplitude))
    expected.extend(keys(duration, amplitude, [0.0]))
    require(len(clip.entries) == len(expected) and all(
        (a.type, a.subtype, a.bone, a.time, a.data2) == (b.type, b.subtype, b.bone, f32(b.time/1000)*1000, list(map(f32, b.data2)))
        for a, b in zip(clip.entries, expected)), 'Blink clip key readback differs')
    return len(expected)


def write_output(output, archive, entries, manifest):
    created_dir = not output.exists()
    if created_dir:
        output.mkdir()
    published = []
    try:
        # Validate the full pack in staging, then publish the manifest last.
        with TemporaryDirectory(prefix='.blink-', dir=output) as directory:
            stage = Path(directory)
            paths = archive.write_patch(stage / PATCH, entries)
            expected = {(entry.file_id, entry.type_id): entry for entry in entries}
            require(read_archive(paths[0]).entries == expected, 'Blink patch failed full resource readback')
            manifest['files'] = {path.name: digest(path.read_bytes()) for path in paths}
            report = stage / 'blink.json'
            report.write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf-8')
            for path in (*paths, report):
                dest = output / path.name
                with path.open('rb') as raw, dest.open('xb') as target:
                    published.append(dest)
                    copyfileobj(raw, target)
    except BaseException:
        for dest in published:
            dest.unlink()
        if created_dir:
            output.rmdir()
        raise


def guid_n(value):
    require(re.fullmatch(r'[0-9a-fA-F]{32}', value), 'Expected a GUID in N format (32 hexadecimal digits)')
    return value.lower()


def build(args):
    sidecar = getattr(args, 'studio_sidecar', None)
    sidecar_sha = getattr(args, 'sidecar_sha', None)
    require((sidecar is None) == (sidecar_sha is None), 'Studio sidecar and SHA must be provided together')
    scale = getattr(args, 'studio_scale', None)
    require(scale is None or sidecar is not None, 'Studio scale requires a Studio sidecar')
    scale = 1.0 if scale is None else scale
    require(math.isfinite(scale) and 0 < scale <= 10, 'Invalid Studio model scale')
    studio_vpk = getattr(args, 'studio_source_vpk', None)
    studio_vpk_sha = getattr(args, 'studio_vpk_sha', None)
    studio_unit = getattr(args, 'studio_unit', None)
    require((studio_vpk is None) == (studio_vpk_sha is None) and (not (studio_vpk or studio_unit) or sidecar is not None),
            'Studio source identity requires a Studio sidecar and the VPK SHA when applicable')
    studio = expression = None
    dynamic_mdl = False
    source_vpk = getattr(args, 'source_vpk', None)
    require((source_vpk is None) != (sidecar is None), 'Provide either the original --source-vpk or the Studio sidecar')
    from . import eyelid_binding
    recipe = load_recipe(BLINK_DONOR_RECIPE)
    if source_vpk is not None:
        from . import mdl_blink
        expression, mdl, vvd = mdl_blink.read_vpk(source_vpk, args.source_sha, with_geometry=True)
        require(expression is not None, 'Selected Source MDL has no blink controller')
        identity = expression.source_sha
        provenance = dict(sourceVpkSha256=identity, sourceMdlBlink=expression.report())
    else:
        from . import studio_blink
        require(re.fullmatch(r'[0-9a-fA-F]{64}', args.source_sha), 'Studio source ZIP SHA must be 64 hexadecimal digits')
        studio = studio_blink.resolve(sidecar, recipe['helpers']['hashes'], sidecar_sha,
                                     file_id(studio_unit) if studio_unit else None, studio_vpk, studio_vpk_sha)
        require(studio.vpk_sha == studio_vpk_sha, 'Studio blink source VPK identity changed after selection')
        identity = f'studio/{args.source_sha.lower()}'
        provenance = dict(sourceZipSha256=args.source_sha.lower(), sidecarSha256=sidecar_sha,
                          shapeKey='blink', studioSourceShapeKeys=studio.shape_keys, studioRelativeScale=scale)
        if studio.vpk_sha is not None:
            provenance['studioSourceVpkSha256'] = studio.vpk_sha
    model, route = map(guid_n, (args.model_id, args.route_token))
    seed = random.SystemRandom().getrandbits(64)
    gaps, onsets, duration = make_schedule(args.interval, seed)
    require(gaps == [b - a for a, b in zip(onsets, onsets[1:] + [onsets[0] + duration])]
            and 0 < onsets[0] and onsets[-1] + BLINK_FRAMES <= duration, 'Invalid circular blink schedule')
    output = args.output.resolve()
    for root in (args.model_payload, args.model_root, args.game_data, RECIPES, *(p for p in (source_vpk, sidecar, studio_vpk) if p is not None)):
        source = root.resolve()
        require(not (source.is_relative_to(output) or output.is_relative_to(source)), 'Blink output must not overlap its inputs')
    require(not output.exists() or (output.is_dir() and not any(output.iterdir())), 'Blink output must be a new or empty directory')
    match_recipe = recipe
    expected_source = None
    if studio is not None:
        expected_source = studio.source.file_id
        neutral = studio_blink.scaled_neutral(args.model_payload, studio, scale)
        match_recipe = {'neutral': neutral}
    elif expression is not None:
        expected_source, neutral = eyelid_binding.helmet_spec(args.model_payload)
        # Preserve the exact R2 output on the reference geometry; all other MDLs
        # and conversions (including a different scale) use geometric matching.
        reference = recipe['neutral']
        dynamic_mdl = not (all(neutral[key] == reference[key]
                               for key in ('tocSha256', 'gpuSha256', 'sectionFingerprints'))
                           and mdl_map_matches(recipe, expression))
        if dynamic_mdl:
            match_recipe = {'neutral': neutral}
    archive, heads = find_heads(args.model_payload, args.model_root, args.head_merge, match_recipe,
                                expected_source=expected_source)
    namespace = f'hd2modmanager/offline-blink/v1/{identity}/{model}/{route}'
    resources = {name: hash64(f'{namespace}/{name}') for name in ('bones', 'machine', 'animation')}
    require(len(set(resources.values())) == 3 and {0, *(x.file_id for x in archive.entries.values())}.isdisjoint(resources.values()),
            'Blink resource namespace collides with a compiled resource')
    if studio is not None or dynamic_mdl:
        # find_heads guarantees identical neutral TOC/GPU for all effective IDs. Keep
        # each target's entry fields; bind once in Studio's unscaled source frame.
        if studio is not None:
            entry, info, amplitude = eyelid_binding.write_binding(heads[0], studio.plan, neutral,
                                                                  recipe['helpers']['hashes'], resources)
        else:
            entry, info, amplitude = eyelid_binding.bind_head(heads[0], expression, mdl, vvd, neutral,
                                                              recipe['helpers']['hashes'], resources)
        bound = [replace(head, toc_data=entry.toc_data, gpu_data=entry.gpu_data) for head in heads]
        proof = [dict(info, fileId=f'{head.file_id:016x}') for head in heads]
    else:
        bound, proof = zip(*(bind_head(head, recipe, resources, gpu=bind_mdl_skin(head, recipe, expression))
                              for head in heads))
        amplitude = recipe['binding']['amplitude']
    dependencies = make_dependencies(args.game_data, recipe, resources)
    clip, pids = bake_clip(onsets, duration, amplitude)
    count = validate_clip(clip, onsets, duration, amplitude)
    animation = TocEntry(resources['animation'], ANIMATION_TYPE_ID, clip)
    manifest = dict(schema='hd2-offline-blink-v1', sourceModelNodeId=model, routeToken=route,
                    headMergeIntoBody=args.head_merge == 'merged', headUnits=list(proof),
                    resources={key: f'{value:016x}' for key, value in resources.items()},
                    **provenance, sourceHeadMerge=args.head_merge,
                    interval=args.interval, workerPids=pids, keyCount=count,
                    schedule=dict(seed=seed, fps=FPS, gaps=gaps, onsets=onsets, lengthFrames=duration))
    write_output(output, archive, [*bound, *dependencies, animation], manifest)
    return manifest


def main(argv):
    if argv and argv[0] == '--probe-vpk':
        probe_parser = argparse.ArgumentParser(prog='offline-blink --probe-vpk', description='Read-only MDL blink preflight')
        probe_parser.add_argument('source', type=Path)
        args = probe_parser.parse_args(argv[1:])
        print(json.dumps(probe_vpk(args.source), allow_nan=False))
        return 0
    if argv and argv[0] == '--probe-studio':
        from . import studio_blink
        probe_parser = argparse.ArgumentParser(prog='offline-blink --probe-studio', description='Read-only Studio blink preflight')
        probe_parser.add_argument('sidecar', type=Path)
        probe_parser.add_argument('--studio-source-vpk', type=Path)
        args = probe_parser.parse_args(argv[1:])
        hashes = load_recipe(BLINK_DONOR_RECIPE)['helpers']['hashes']
        print(json.dumps(studio_blink.probe(args.sidecar, hashes, args.studio_source_vpk), allow_nan=False))
        return 0
    parser = argparse.ArgumentParser(prog='offline-blink', description=__doc__)
    parser.add_argument('--model-payload', type=Path, required=True)
    parser.add_argument('--model-root', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--source-vpk', type=Path, help='Frozen original VPK (required for a VPK blink)')
    parser.add_argument('--source-sha', required=True, help='Source VPK or Studio ZIP SHA-256')
    parser.add_argument('--studio-sidecar', type=Path)
    parser.add_argument('--sidecar-sha')
    parser.add_argument('--studio-unit')
    parser.add_argument('--studio-source-vpk', type=Path)
    parser.add_argument('--studio-vpk-sha')
    parser.add_argument('--studio-scale', type=float, help='Uniform model scale relative to the original Studio ZIP (default: 1.0)')
    parser.add_argument('--head-merge', choices=('helmet', 'merged'), required=True)
    parser.add_argument('--interval', default='4-6')
    parser.add_argument('--game-data', type=Path, required=True)
    parser.add_argument('--model-id', required=True)
    parser.add_argument('--route-token', required=True)
    args = parser.parse_args(argv)
    try:
        report = build(args)
    except (ValueError, OSError, EOFError, RuntimeError, KeyError, TypeError, IndexError, AttributeError, OverflowError, struct.error) as error:
        print(f'offline-blink: {error}', file=sys.stderr)
        return 1
    print(json.dumps(report))
    return 0
