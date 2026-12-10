"""Bind Source MDL blink deltas to a converted HD2 head Unit."""
from collections import defaultdict
from dataclasses import dataclass, replace
import math
from statistics import median
import struct

from . import offline_blink as blink
from .formats import UnitData
from .native_skeleton import bone_name_hash
from .studio_blink import inverse3

SKIN = struct.Struct('<4e4B')
VERTEX_STRIDE = 44
MATCH_DISTANCE = 0.00015  # metres; UV0 is matched exactly first


def u32(raw, at):
    return struct.unpack_from('<I', raw, at)[0]


def offsets(raw, start):
    return [start + u32(raw, start + 4 + i * 4) for i in range(u32(raw, start))]


def offset_table(blocks):
    table = bytearray(struct.pack('<I', len(blocks)))
    at = 4 + len(blocks) * 4
    for block in blocks:
        table += struct.pack('<I', at)
        at += len(block)
    return table + b''.join(blocks)


def replace_section(toc, start, end, data, pointers):
    data += bytes((start - len(data)) % 16)
    out = bytearray(toc[:start] + data + toc[end:])
    growth = len(data) - (end - start)
    for header in pointers:
        p = u32(toc, header)
        if p not in (0, 0xffffffff):
            struct.pack_into('<I', out, header, p + growth)
    return out


def helmet_spec(payload):
    head, = [(rid, row) for rid, row in blink.unit_rows(payload).items() if row['slot'] == 'Helmet']
    rid, row = head
    unit = blink.read_archive(payload / blink.PATCH).get_entry(rid, blink.UNIT_TYPE_ID)
    return rid, dict(sectionFingerprints=blink.fingerprints(row), tocSize=len(unit.toc_data),
                     tocSha256=blink.digest(unit.toc_data), gpuSize=len(unit.gpu_data),
                     gpuSha256=blink.digest(unit.gpu_data),
                     modelScale=blink.read_json(payload / 'single-hd2-bind.json')['modelScale'])


def vvd_vertices(expression, mdl, vvd, scale):
    blink.require(vvd[:4] == b'IDSV' and vvd[8:12] == mdl[8:12], 'VVD does not belong to the blink MDL')
    # VVD records are addressed by the model byte offset and the mesh vertex offset.
    # Keep neutral-only candidates so a shared UV does not pull hair or seams into the blink.
    source = defaultdict(list)
    data = u32(vvd, 56)
    for bi, mi, xi in sorted({key[:3] for key in expression.deltas}):
        body = u32(mdl, 236) + bi * 16
        model = body + u32(mdl, body + 12) + mi * 148
        mesh = model + u32(mdl, model + 76) + xi * 116
        start = data + u32(mdl, model + 84) + 48 * u32(mdl, mesh + 12)
        for j in range(u32(mdl, mesh + 8)):
            at = start + 48 * j
            xyz = struct.unpack_from('<3f', vvd, at + 16)
            point = tuple(a * b for a, b in zip(xyz, scale))
            key = bi, mi, xi, j
            source[vvd[at + 40:at + 48]].append((point, key))
    return source


def mesh_vertices(toc, gpu, streams, mesh, source):
    stream = streams[u32(toc, mesh + 60)]
    stride = u32(toc, stream + 356)
    blink.require(stride == VERTEX_STRIDE, 'Unsupported converted Helmet vertex stride')
    base = u32(toc, stream + 416)
    section = mesh + 128 + 4 * u32(toc, mesh + 104)
    # Converted sections often share an entire LOD vertex buffer across materials.
    ranges = defaultdict(set)
    for i in range(u32(toc, mesh + 120)):
        material, first, size = struct.unpack_from('<3I', toc, section + 24 * i)
        ranges[first, size].add(material)
    used = defaultdict(set)
    for (first, size), materials in ranges.items():
        for at in range(base + first * stride, base + (first + size) * stride, stride):
            if bytes(gpu[at + 16:at + 24]) in source:
                used[at].update(materials)
    return [(at, materials, struct.unpack_from('<3f', gpu, at), source[bytes(gpu[at + 16:at + 24])])
            for at, materials in used.items()]


def match_lod(vertices, expression, scale, inv, remaps, indices, gpu, head):
    anchors = [tuple(a - b for a, b in zip(pos, candidates[0][0]))
               for _, _, pos, candidates in vertices if len(candidates) == 1]
    blink.require(anchors, 'Cannot align Source eyelids with the converted Helmet')
    translation = tuple(map(median, zip(*anchors)))
    moved = []
    for at, materials, target, candidates in vertices:
        aligned = tuple(a - b for a, b in zip(target, translation))
        pos, key = min(candidates, key=lambda candidate: math.dist(candidate[0], aligned))
        delta = expression.deltas.get(key)
        if delta is None or math.dist(pos, aligned) > MATCH_DISTANCE:
            continue
        w, x, y, z, bone, *_ = SKIN.unpack_from(gpu, at + 32)
        blink.require((w, x, y, z) == (1, 0, 0, 0)
                      and all(indices[remaps[mat][bone]] == head for mat in materials),
                      'An eyelid vertex is not entirely weighted to the head')
        world = tuple(a * b for a, b in zip(delta, scale))
        local = tuple(sum(world[j] * inv[j][k] for j in range(3)) for k in range(3))
        moved.append((at + 32, bone, local))
    blink.require(moved, 'No Source eyelid vertices matched this Helmet LOD')
    return moved


def bone_info(toc, at, head, children):
    n, mat, real, remap = struct.unpack_from('<4I', toc, at)
    blink.require(n > 0 and 16 <= mat and mat + 64 * n <= real and real + 4 * n <= remap,
                  'Invalid Helmet inverse bind or palette offsets')
    indices = struct.unpack_from(f'<{n}I', toc, at + real)
    table = at + remap
    remaps = []
    records = bytearray(toc[table:table + 4])
    values = bytearray()
    offset = 4 + u32(toc, table) * 8
    size = u32(toc, table + 8)
    for i in range(u32(toc, table)):
        rel, count = struct.unpack_from('<2I', toc, table + 4 + i * 8)
        blink.require(count == size and size + len(children) <= 256, 'Unsupported Helmet material palettes')
        remaps.append(struct.unpack_from(f'<{count}I', toc, table + rel))
        records += struct.pack('<2I', offset + len(values), count + len(children))
        values += struct.pack(f'<{count + len(children)}I', *remaps[-1], *range(n, n + len(children)))
    new_n = n + len(children)
    head_bind = at + mat + 64 * indices.index(head)
    block = (struct.pack('<4I', new_n, 16, 16 + 64 * new_n, 16 + 68 * new_n)
             + toc[at + mat:at + mat + 64 * n] + toc[head_bind:head_bind + 64] * len(children)
             + struct.pack(f'<{new_n}I', *indices, *children) + records + values)
    return block, indices, remaps, size


def add_transforms(toc, count, parent, hashes, resources):
    start = u32(toc, 0x34)
    local, world, parents, names = blink.raw_transform_spans(toc, count, count)
    identity = struct.pack('<16f', 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, 0)
    n = len(hashes)
    data = (struct.pack('<I', count + n) + toc[start + 4:start + 16]
            + local + identity * n + world + world[parent * 64:(parent + 1) * 64] * n
            + parents + struct.pack('<HH', 1, parent) * n + names + struct.pack(f'<{n}I', *hashes))
    out = replace_section(toc, start, u32(toc, 0x4c), data,
                          (0x4c, 0x50, 0x54, 0x58, 0x5c, 0x60, 0x64, 0x70))
    struct.pack_into('<Q', out, 8, resources['bones'])
    struct.pack_into('<Q', out, 32, resources['machine'])
    return out


@dataclass
class SkinPlan:
    parent: int
    count: int
    bone_blocks: list
    moved: list


def prepare_skin(entry, hashes):
    toc = entry.toc_data
    original = UnitData.parse(toc)
    blink.require(not (original.bones_ref or original.state_machine_ref) and not set(hashes).intersection(original.name_hashes),
                  'Helmet already has an animator or blink helper nodes')
    matches = [i for i, value in enumerate(original.name_hashes) if value == bone_name_hash('head')]
    blink.require(len(matches) == 1, 'Helmet does not have exactly one head bone')
    parent, = matches
    count = len(original.name_hashes)
    blink.require(count + len(hashes) < 65536, 'Helmet cannot fit the blink helper nodes')
    _, world, _, _ = blink.raw_transform_spans(toc, count, count)
    frame = tuple(struct.unpack_from('<3f', world, 64 * parent + 16 * i) for i in range(3))
    inv = inverse3(frame)
    children = tuple(range(count, count + len(hashes)))
    bone_blocks = [bone_info(toc, at, parent, children) for at in offsets(toc, u32(toc, 0x58))]
    return parent, count, inv, bone_blocks


def bind_head(entry, expression, mdl, vvd, neutral, hashes, resources):
    toc, gpu = entry.toc_data, entry.gpu_data
    parent, count, inv, bones = prepare_skin(entry, hashes)
    factor = neutral['modelScale'] * 0.0254
    scale = -factor, -factor, factor
    source = vvd_vertices(expression, mdl, vvd, scale)
    streams = offsets(toc, u32(toc, 0x5c))
    meshes_at = u32(toc, 0x64)
    moved = []
    for mesh in offsets(toc, meshes_at):
        lod = u32(toc, mesh + 56)
        _, indices, remaps, first_helper = bones[lod]
        vertices = mesh_vertices(toc, gpu, streams, mesh, source)
        changes = match_lod(vertices, expression, scale, inv, remaps, indices, gpu, parent)
        moved.append((first_helper, changes))
    return write_binding(entry, SkinPlan(parent, count, [row[0] for row in bones], moved), neutral, hashes, resources)


def write_binding(entry, plan, neutral, hashes, resources):
    toc, gpu = entry.toc_data, entry.gpu_data
    parent, count, blocks, moved = plan.parent, plan.count, plan.bone_blocks, plan.moved
    bones_at, streams_at = (u32(toc, x) for x in (0x58, 0x5c))
    blink.require(blink.digest(toc) == neutral['tocSha256'] and blink.digest(gpu) == neutral['gpuSha256'],
                  'Blink skin plan belongs to a different neutral head')
    # Keep quantization fine; grow the clip amplitude only to fit this Helmet's largest delta.
    amplitude = 1.05 * max(sum(map(abs, local)) for _, changes in moved for _, _, local in changes)
    blink.require(amplitude > 0 and math.isfinite(blink.f32(amplitude)), 'Invalid blink helper travel')
    output = bytearray(gpu)
    for first_helper, changes in moved:
        for at, head, local in changes:
            quanta = [round(abs(v) / amplitude * 2048) for v in local]
            ids = [first_helper + 2 * i + int(v < 0) for i, v in enumerate(local)]
            SKIN.pack_into(output, at, (2048 - sum(quanta)) / 2048, *(q / 2048 for q in quanta), head, *ids)
    toc = replace_section(toc, bones_at, streams_at, offset_table(blocks),
                          (0x5c, 0x60, 0x64, 0x70))
    toc = add_transforms(toc, count, parent, hashes, resources)
    proof = dict(fileId=f'{entry.file_id:016x}', originalTocSha256=neutral['tocSha256'], originalGpuSha256=neutral['gpuSha256'],
                 blinkTocSha256=blink.digest(toc), blinkGpuSha256=blink.digest(output), count=count + len(hashes),
                 eyelidVerticesByLod=[len(changes) for _, changes in moved])
    return replace(entry, toc_data=toc, gpu_data=output), proof, amplitude
