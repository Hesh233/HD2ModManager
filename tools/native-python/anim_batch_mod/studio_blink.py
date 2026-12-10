"""Validate Studio v1 shape deltas against their own ZIP head, not a sample recipe."""
from bisect import bisect_left, bisect_right
from dataclasses import dataclass
from hashlib import sha1
import json
import math
import re
import struct

from . import offline_blink as blink

SIDECAR_SUFFIX = '.shapekeys.json'
# This bounds editor JSON, not an in-game Lua resource. Exports include all expressions.
MAXIMUM_SIDECAR_BYTES = 32 * 1024 * 1024
TRANSFORM_ROW = struct.Struct('<16f')
# Packed interleaved Unit streams (UnitStreamAbiProfiles.cs).
COMMON_FORMATS = {0: 4, 1: 8, 2: 12, 3: 16, 4: 4}
STREAM_FORMATS = [({**COMMON_FORMATS, 20: 16, 24: 4, 25: 4, 26: 4, 29: 4, 31: 8}, 31, 24),
                  ({**COMMON_FORMATS, 24: 16, 28: 4, 29: 4, 30: 4, 33: 4, 35: 8}, 35, 28)]


@dataclass
class StudioInput:
    source: object
    sha: str
    plan: object
    shape_keys: list[str]
    vpk_sha: str | None


class LegacyBlinkNeedsSource(ValueError):
    pass


def inverse3(frame):
    (a, b, c), (d, e, f), (g, h, i) = frame
    adjugate = ((e*i-f*h, c*h-b*i, b*f-c*e), (f*g-d*i, a*i-c*g, c*d-a*f), (d*h-e*g, b*g-a*h, a*e-b*d))
    determinant = sum(x * row[0] for x, row in zip(frame[0], adjugate))
    blink.require(math.isfinite(determinant) and abs(determinant) > 1e-12, 'Invalid head bind basis')
    return tuple(tuple(x / determinant for x in row) for row in adjugate)


def read_shapes(doc, load_vpk):
    blink.require(doc['format'] == 'hd2pbs-head-shapekeys' and doc['version'] == 1,
                  'Unsupported Studio shape-key format')
    shapes = {}
    for mesh in doc['meshes']:
        keys = mesh['keys']
        direct = [key for key in keys if key['name'].casefold() == 'blink']
        if not direct:
            continue
        blink.require(len(direct) == 1, 'Ambiguous Studio blink keys on one mesh')
        key, = direct
        key = select_shape_key(mesh, key, load_vpk)
        n = mesh['vertex_count']
        digest = mesh['basis_digest']
        blink.require(type(n) is int and 0 < n <= 65536 and re.fullmatch(r'[0-9a-f]{40}', digest),
                      'Invalid Studio vertex count or Basis digest')
        blink.require(key['relative'] == 'Basis' and (key['value'], key['min'], key['max']) == (0, 0, 1),
                      'Studio blink must have a neutral relative Basis with range 0..1')
        deltas = key['deltas']
        blink.require(len(deltas) == n and all(isinstance(v, list) and len(v) == 3 and all(
            type(x) in (int, float) and math.isfinite(x) for x in v) for v in deltas), 'Malformed Studio blink deltas')
        moved = [(i, v) for i, v in enumerate(deltas) if any(v)]
        blink.require(moved, 'Studio blink does not displace any vertices')
        signature = n, digest
        blink.require(signature not in shapes or shapes[signature][1] == moved,
                      'Conflicting Studio blink shapes share the same Basis')
        shapes[signature] = key['name'], moved
    blink.require(shapes, 'No Studio blink shape key')
    return shapes


def select_shape_key(mesh, key, load_vpk):
    from .mdl_blink import RuleProgram

    def tagged(model):
        return [g for g in model['geometry'] if g['key'] == key['name']]

    # An authored shape without a Source descriptor tag is the authority. Older Studio
    # versions also named a raw descriptor "blink" without checking its controller.
    models = [m for m in mesh.get('source_flex', {}).values()
              if m.get('format') == 'hd2pbs-source-flex-channels' and m.get('version') == 1 and tagged(m)]
    if not models:
        return key

    def direct_blink(model):
        controllers = model['controllers']
        controller = [i for i, c in enumerate(controllers) if c['name'].casefold() == 'blink']
        if len(controller) != 1:
            return False
        rules = [(r['flexdesc'], [(op['op'], (struct.unpack('<i', struct.pack('<f', op['value']))[0]
                  if op['op'] == 1 else op['index'])) for op in r['ops']]) for r in model['rules']]
        program = RuleProgram(rules, len(model['flexdesc']), [(c['min'], c['max']) for c in controllers], controller[0])
        tag, = tagged(model)
        targets = tuple(tag[f'target{i}'] for i in range(4))
        from .mdl_blink import flex_weight
        pair = (tag['flexdesc'], tag['partner'] or tag['flexdesc'])
        return all(program.reads_blink(fd) and tuple(flex_weight(w, targets) for w in program.weights(fd)) == (0, 1)
                   for fd in pair)

    if all(direct_blink(model) for model in models):
        return key

    # Legacy v1 JSON doesn't serialize the MDL eyeball table or per-vertex side. Check the
    # matching original source. Raw sidecar deltas are usable only when both sides make
    # the same full 0->1 transition and the geometry records identify that one shape.
    expression = load_vpk()
    selected = [m for m in models if m.get('mdl_sha256') == expression.mdl_sha]
    blink.require(len(selected) == 1, 'Source VPK MDL does not match the Studio flex metadata')
    model, = selected
    branches = expression.branches
    blink.require(model.get('geometry_complete') is True and model.get('geometry_scope') == 'first_model'
                  and branches and all(b['location'][:2] == (0, 0) and b['primaryWeights'] == (0.0, 1.0)
                                       and b['partnerWeights'] in (None, (0.0, 1.0)) for b in branches),
                  'Legacy Studio export does not encode this blink completely; export an explicit closed-eye shape')
    signature = {(b['target'], b['partner'] or 0, tuple(b['interval'])) for b in branches}
    blink.require(len(signature) == 1, 'Legacy Studio export has multiple blink branches; export an explicit closed-eye shape')
    matches = [g for g in model['geometry'] if (g['flexdesc'], g['partner'], tuple(g[f'target{i}'] for i in range(4))) in signature
               and set(g['mesh_indexes']) == {b['location'][2] for b in branches}
               and set(g['mesh_rule_indexes']) == {b['location'][3] for b in branches}]
    blink.require(len(matches) == 1, 'Legacy Studio geometry does not uniquely identify the MDL blink branch')
    names = [k for k in mesh['keys'] if k['name'] == matches[0]['key']]
    blink.require(len(names) == 1, 'The confirmed Source blink shape is missing or duplicated')
    return names[0]


def helmet_slot(toc, u32):
    # Same length-prefixed customization fields as UnitMeshReader, not Blender object names.
    start = u32(toc, 0x4c)
    if start in (0, 0xffffffff):
        return False
    body = start + 24
    slot = body + 4 + u32(toc, body) + 12
    size = u32(toc, slot)
    return toc[slot + 4:slot + 4 + size].rstrip(b'\0') == b'HelldiverCustomizationSlot_Helmet'


def stream_layout(toc, at, stride):
    count = struct.unpack_from('<Q', toc, at + 328)[0]
    blink.require(0 < count <= 16, 'Unsupported Studio vertex component table')
    components = [struct.unpack_from('<3I', toc, at + 8 + 20 * i) for i in range(count)]
    layouts = set()
    for sizes, half4, uint8 in STREAM_FORMATS:
        if any(fmt not in sizes for _, fmt, _ in components):
            continue
        cursor = 0
        pos, skin, ids = [], [], []
        for kind, fmt, index in components:
            if kind == 0:
                pos.append((fmt, index, cursor))
            elif kind == 7:
                skin.append((fmt, index, cursor))
            elif kind == 6:
                ids.append((fmt, index, cursor))
            cursor += sizes[fmt]
        if cursor == stride and len(pos) == len(skin) == len(ids) == 1:
            (pf, pi, p), (sf, si, s), (bf, bi, b) = pos[0], skin[0], ids[0]
            if (pf, sf, bf, pi, si, bi, b - s) == (2, half4, uint8, 0, 0, 0, 8):
                layouts.add((p, s))
    blink.require(len(layouts) == 1, 'Unsupported Studio position/skin stream layout')
    return layouts.pop()


def skin_plan(entry, shapes, hashes):
    from .eyelid_binding import SKIN, SkinPlan, offsets, prepare_skin, u32
    toc, gpu = entry.toc_data, entry.gpu_data
    parent, count, inv, bones = prepare_skin(entry, hashes)
    streams = offsets(toc, u32(toc, 0x5c))
    used, moved = set(), []
    consumers, edits = [], []
    for owner, mesh in enumerate(offsets(toc, u32(toc, 0x64))):
        lod, index = struct.unpack_from('<2I', toc, mesh + 56)
        if lod == index == 0xffffffff:  # no culling vertex stream
            continue
        st = streams[index]
        nverts, stride = struct.unpack_from('<2I', toc, st + 352)
        base, buffer_size = struct.unpack_from('<2I', toc, st + 416)
        blink.require(nverts * stride <= buffer_size <= len(gpu) - base,
                      'Studio LOD exceeds its declared vertex buffer')
        if lod == 0xffffffff:  # culling mesh uses positions but does not bind skin
            if nverts and stride:
                consumers.append((base, base + nverts * stride, owner))
            continue
        position, skin = stream_layout(toc, st, stride)
        section = mesh + 128 + 4 * u32(toc, mesh + 104)
        ranges = [struct.unpack_from('<3I', toc, section + 24 * i) for i in range(u32(toc, mesh + 120))]
        blink.require(ranges and all(n > 0 and start + n <= nverts for _, start, n in ranges), 'Invalid Studio LOD vertex ranges')
        first = min(start for _, start, _ in ranges)
        n = max(start + size for _, start, size in ranges) - first
        offset = base + first * stride
        blink.require(0 < n <= 65536, 'Unsupported Studio LOD vertex count')
        consumers.extend((base + start * stride, base + (start + length) * stride, owner)
                         for _, start, length in ranges)
        basis = sha1()
        for i in range(n):
            xyz = struct.unpack_from('<3f', gpu, offset + i * stride + position)
            blink.require(all(map(math.isfinite, xyz)), 'Non-finite Studio Basis vertex')
            basis.update('{:.4f},{:.4f},{:.4f};'.format(*xyz).encode('ascii'))
        signature = n, basis.hexdigest()
        blink.require(signature in shapes, 'Studio Basis digest or vertex order does not match every rendered Helmet LOD')
        used.add(signature)
        _, changes = shapes[signature]
        _, indices, remaps, helper = bones[lod]
        lod_moves = []
        for i, delta in changes:
            at = offset + i * stride + skin
            w, x, y, z, joint, *_ = SKIN.unpack_from(gpu, at)
            materials = {mat for mat, start, size in ranges if start <= first + i < start + size}
            blink.require((w, x, y, z) == (1, 0, 0, 0) and materials
                          and all(indices[remaps[mat][joint]] == parent for mat in materials),
                          'A Studio blink vertex is not entirely weighted to the head')
            edits.append((at, owner))
            local = tuple(sum(delta[j] * inv[j][k] for j in range(3)) for k in range(3))
            lod_moves.append((at, joint, local))
        moved.append((helper, lod_moves))
    blink.require(moved and used == set(shapes), 'Studio blink does not belong to exactly one rendered Helmet Unit')
    # An edit must not change bytes read by a second LOD (even a neutral vertex) or
    # a different stream layout. Unedited sharing remains supported.
    edits.sort()
    starts = [at for at, _ in edits]
    for start, end, owner in consumers:
        lo = bisect_right(starts, start - SKIN.size)
        hi = bisect_left(starts, end)
        blink.require(all(edit_owner == owner for _, edit_owner in edits[lo:hi]),
                      'Blink would change another mesh in a shared Studio vertex buffer')
    return SkinPlan(parent, count, [row[0] for row in bones], moved)


def resolve(sidecar, hashes, expected_sha=None, expected_unit=None, source_vpk=None, expected_vpk_sha=None):
    from .eyelid_binding import u32
    with sidecar.open('rb') as stream:
        raw = stream.read(MAXIMUM_SIDECAR_BYTES + 1)
    blink.require(0 < len(raw) <= MAXIMUM_SIDECAR_BYTES, 'Studio shape-key JSON is empty or exceeds 32 MiB')
    sha = blink.digest(raw)
    blink.require(expected_sha is None or sha == expected_sha, 'Studio sidecar changed after selection')
    patch_name = sidecar.name.removesuffix(SIDECAR_SUFFIX)
    blink.require(sidecar.name != patch_name and re.fullmatch(rf'{blink.BASE_ARCHIVE_ID}\.patch_\d+', patch_name, re.I),
                  'Studio blink needs a model patch in the supported base archive')
    expression = None

    def load_vpk():
        nonlocal expression
        if source_vpk is None:
            raise LegacyBlinkNeedsSource('Legacy Studio blink alias needs its matching original VPK')
        if expression is None:
            from .mdl_blink import read_vpk
            expression = read_vpk(source_vpk, expected_vpk_sha)
            blink.require(expression is not None, 'The original Source MDL has no blink expression')
        return expression

    shapes = read_shapes(json.loads(raw.decode('utf-8-sig')), load_vpk)
    archive = blink.read_archive(sidecar.with_name(patch_name))
    helmets = [e for e in archive.entries_of_type(blink.UNIT_TYPE_ID) if helmet_slot(e.toc_data, u32)]
    blink.require(len(helmets) == 1 and not helmets[0].stream_data, 'Expected one independent Studio Helmet without streaming data')
    head, = helmets
    blink.require(expected_unit is None or head.file_id == expected_unit, 'Studio Helmet changed after selection')
    plan = skin_plan(head, shapes, hashes)
    return StudioInput(head, sha, plan, sorted({name for name, _ in shapes.values()}),
                       expression.source_sha if expression is not None else None)


def probe(sidecar, hashes, source_vpk=None):
    try:
        selected = resolve(sidecar, hashes, source_vpk=source_vpk)
        return dict(status='ready', sidecarSha256=selected.sha, headUnit=f'{selected.source.file_id:016x}',
                    shapeKeys=selected.shape_keys, sourceVpkSha256=selected.vpk_sha,
                    eyelidVerticesByLod=[len(m) for _, m in selected.plan.moved])
    except LegacyBlinkNeedsSource as error:
        return dict(status='needs-source-vpk', reason=str(error))
    except (ValueError, OSError, EOFError, KeyError, TypeError, IndexError, AttributeError,
            OverflowError, RecursionError, struct.error) as error:
        return dict(status='unavailable', reason=str(error))


def scaled_neutral(payload, selected, scale):
    """Check only the grounded model-root transform may differ from the probed Unit."""
    source = selected.source
    staged = blink.read_archive(payload / blink.PATCH).get_entry(source.file_id, blink.UNIT_TYPE_ID)
    blink.require(staged is not None and staged.gpu_data == source.gpu_data and not staged.stream_data,
                  'Studio Helmet GPU/stream changed after import')
    old, new = source.toc_data, staged.toc_data
    count = selected.plan.count
    if scale == 1.0:
        blink.require(old == new, 'Studio Helmet TOC changed after import')
    else:
        start = struct.unpack_from('<I', old, 0x34)[0] + 16
        end = start + 2 * TRANSFORM_ROW.size * count
        blink.require(old[:start] == new[:start] and old[end:] == new[end:] and len(new) == len(old),
                      'Scaled Studio Helmet changed data outside the bind matrices')
        local, world, _, _ = blink.raw_transform_spans(old, count, count)
        new_local, new_world, _, _ = blink.raw_transform_spans(new, count, count)
        unit = blink.UnitData.parse(old)
        root = unit.parents.index(None)
        bind = blink.read_json(payload / 'single-hd2-bind.json')
        blink.require(bind.get('version') == 1 and bind.get('policy') == 'hd2-uniform-root-scale-grounded-v1'
                      and 0 < bind['modelScale'] <= 10, 'Missing Studio uniform-scale bind certificate')
        hashes, matrices = bind['driverHashes'], bind['driverWorld']
        root_hash = unit.name_hashes[root]
        blink.require(len(hashes) == len(matrices) and hashes.count(root_hash) == 1,
                      'Studio bind certificate has no unique driver root')
        row = TRANSFORM_ROW.size
        factor = blink.f32(scale)
        driver = matrices[hashes.index(root_hash)]
        same = lambda a, b: len(a) == len(b) and all(math.isclose(x, y, rel_tol=1e-6, abs_tol=1e-6) for x, y in zip(a, b))
        blink.require(same(TRANSFORM_ROW.unpack_from(new_world, root * row), driver), 'Studio driver root does not match its bind certificate')
        shift = driver[14] - blink.f32(TRANSFORM_ROW.unpack_from(world, root * row)[14] * factor)
        for i, parent in enumerate(unit.parents):
            at = i * row
            if parent is None:
                a = TRANSFORM_ROW.unpack_from(local, at)
                b = TRANSFORM_ROW.unpack_from(new_local, at)
                expected = tuple(x * factor + (shift if k == 2 else 0) for k, x in enumerate(a[9:15]))
                blink.require(same(b[9:15], expected) and local[at:at + 36] == new_local[at:at + 36]
                              and local[at + 60:at + row] == new_local[at + 60:at + row], 'Unexpected Studio root locals')
            else:
                blink.require(local[at:at + row] == new_local[at:at + row], 'Studio child locals changed')
            expected = [x if k % 4 == 3 else x * factor for k, x in enumerate(TRANSFORM_ROW.unpack_from(world, at))]
            expected[14] += shift
            blink.require(same(TRANSFORM_ROW.unpack_from(new_world, at), expected), 'Studio world bind is not uniformly scaled')
    row = blink.unit_rows(payload).get(staged.file_id)
    blink.require(row and row['slot'] == 'Helmet', 'Studio source section map has no matching Helmet Unit')
    return dict(tocSize=len(new), tocSha256=blink.digest(new), gpuSize=len(staged.gpu_data),
                gpuSha256=blink.digest(staged.gpu_data), sectionFingerprints=blink.fingerprints(row))
