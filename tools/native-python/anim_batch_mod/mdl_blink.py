"""Source VPK/MDL blink endpoints; no Crowbar, QCI, game data or skeleton build."""
from collections import defaultdict
from dataclasses import dataclass
from functools import lru_cache
from hashlib import file_digest, sha256
import math
import operator
import struct
from zlib import crc32


MAX_TABLE_BYTES = 16 * 1024 * 1024
MAX_TABLE_RECORDS = 1_000_000
ANONYMOUS_EYELID_PAIR = 'anonymous-eyelid-pair'
# Source SDK studio.h: studiohdr_t, mstudiomodel_t, mstudiomesh_t, mstudioflex_t.
# L4D2 mods stamped 53 can still carry the Source 1 layout. Do not infer a
# Titanfall layout from the version word; validate the declared spans instead.
SUPPORTED_VERSIONS = {49, 53}
BINARY = {4: operator.add, 5: operator.sub, 6: operator.mul, 7: operator.truediv, 13: max, 14: min}


def check(condition, message):
    if not condition:
        raise ValueError(message)


def decode(raw):
    for codec in ('utf-8', 'gbk', 'latin1'):
        try:
            return raw.decode(codec)
        except UnicodeDecodeError:
            pass


def vpk_model_files(tree, stride):
    def text():
        nonlocal cursor
        end = tree.index(0, cursor)
        raw = tree[cursor:end]
        cursor = end + 1
        return raw

    cursor = 0
    rows = {}
    while ext := text():
        while folder := text():
            while stem := text():
                crc, preload, volume, offset, length = struct.unpack_from('<IHHII', tree, cursor)
                if stride == 18:
                    check(tree[cursor + 16:cursor + 18] == b'\xff\xff', 'Invalid VPK entry terminator')
                cursor += stride
                check(cursor + preload <= len(tree), 'VPK preload outside tree')
                if ext.lower() in (b'mdl', b'vvd'):
                    name = decode((b'' if folder == b' ' else folder + b'/') + stem + b'.' + ext.lower())
                    check(name.casefold() not in rows, 'Duplicate VPK model file path')
                    rows[name.casefold()] = (name, crc, cursor, preload, volume, offset, length)
                cursor += preload
    check(cursor == len(tree), 'VPK tree size mismatch')
    return rows


def read_vpk(path, expected_sha=None, *, with_geometry=False):
    """Use the conversion's default model policy: bones first, largest MDL, ordinal path."""
    with path.open('rb') as f:
        md, version, size = struct.unpack('<3I', f.read(12))
        check(md == 0x55aa1234 and version in (1, 2), 'Expected a Source v1/v2 VPK')
        data_length = struct.unpack('<4I', f.read(16))[0] if version == 2 else None
        tree_start = f.tell()
        end = tree_start + size
        check(0 < size <= MAX_TABLE_BYTES, 'VPK tree is empty or oversized')
        tree = f.read(size)
        check(len(tree) == size, 'Truncated VPK tree')
        try:
            files = vpk_model_files(tree, 18)
        except (ValueError, struct.error):
            files = vpk_model_files(tree, 16)
        models = [row for key, row in files.items() if key.endswith('.mdl')]
        if not models:
            return (None, None, None) if with_geometry else None
        file_size = f.seek(0, 2)
        data_end = file_size if data_length is None else end + data_length
        check(data_end <= file_size, 'Truncated VPK data section')

        def read_member(row, minimum):
            name, crc, cursor, preload, volume, offset, length = row
            check(not length or volume == 0x7fff, f'Model file uses an external VPK volume: {name}')
            check(minimum <= preload + length <= MAX_TABLE_BYTES and (not length or end + offset + length <= data_end),
                  f'VPK model file span outside supported bounds: {name}')
            stored = tree[cursor:cursor + preload]
            if length:
                f.seek(end + offset)
                stored += f.read(length)
            check(len(stored) == preload + length and crc32(stored) == crc, f'VPK model file CRC mismatch: {name}')
            return stored

        best = None
        for row in models:
            name, length = row[0], row[-1]
            stored = read_member(row, 160)
            bones = stored.startswith(b'IDST') and struct.unpack_from('<i', stored, 156)[0] > 0
            key = (not bones, -length, name.encode('utf-16-be'))
            if best is None or key < best[0]:
                best = key, name, stored
        _, name, raw = best
        f.seek(0)
        identity = file_digest(f, 'sha256').hexdigest()
        check(expected_sha is None or identity == expected_sha.lower(), 'Source VPK SHA-256 changed after blink selection')
        expression = read_mdl(raw, name, identity)
        if not with_geometry:
            return expression
        vvd = None
        if expression is not None:
            vertex_file = files.get(name[:-4].casefold() + '.vvd')
            check(vertex_file is not None, f'Missing VVD for blink MDL: {name}')
            vvd = read_member(vertex_file, 64)
        return expression, raw, vvd


def flex_weight(value, targets):
    a, b, c, d = targets
    if value <= a or value >= d:
        return 0.0
    if value < b:
        return (value - a) / (b - a)
    if value > c:
        return (d - value) / (d - c)
    return 1.0


def blend_pair(primary, partner, side):
    return primary + (partner - primary) * (side / 255)


class RuleProgram:
    """Evaluate only live geometry dependencies, with Source's sequential FETCH2.

    An unrelated rule may contain an unfamiliar opcode or write the same descriptor.
    A live rule with an unsupported opcode is an error, not a guessed eyelid pose.
    """
    def __init__(self, rules, descriptors, ranges, blink):
        writers = defaultdict(list)
        refs = []
        self.depends = []
        for idx, (target, ops) in enumerate(rules):
            check(0 <= target < descriptors, 'Invalid MDL rule target')
            reads = {}
            uses_blink = False
            for code, operand in ops:
                if code == 3:
                    check(0 <= operand < descriptors, 'Invalid MDL FETCH2 index')
                    reads[operand] = writers[operand][-1] if writers[operand] else None
                    uses_blink |= reads[operand] is not None and self.depends[reads[operand]]
                elif code in (2, 15, 16, 17, 20, 21):
                    check(0 <= operand < len(ranges), 'Invalid MDL controller index')
                    uses_blink |= operand == blink
            refs.append(reads)
            self.depends.append(uses_blink)
            writers[target].append(idx)
        self.writers = writers
        self.refs = refs
        self.rules = rules
        self.ranges = ranges
        self.blink = blink
        self.eval = lru_cache(maxsize=None)(self._eval)

    def _last(self, target):
        return self.writers[target][-1] if self.writers[target] else None

    def reads_blink(self, target):
        idx = self._last(target)
        return idx is not None and self.depends[idx]

    def weights(self, target):
        idx = self._last(target)
        return self.eval(idx, False), self.eval(idx, True)

    def _eval(self, idx, closed):
        if idx is None:
            return 0.0
        target, ops = self.rules[idx]
        stack = []
        for code, operand in ops:
            if code == 1:  # CONST stores float bits in the integer operand slot
                stack.append(struct.unpack('<f', struct.pack('<i', operand))[0])
            elif code == 2:  # FETCH1: all other controllers at physical zero, clamped to their ranges
                low, high = self.ranges[operand]
                value = float(closed) if operand == self.blink else 0.0
                stack.append(max(low, min(high, value)))
            elif code == 3:
                stack.append(self.eval(self.refs[idx][operand], closed))
            elif code in BINARY:
                check(len(stack) >= 2, 'MDL flex rule stack underflow')
                b, a = stack.pop(), stack.pop()
                # Source's DIV does not divide by a value below the small positive cutoff.
                stack.append(0.0 if code == 7 and b <= 0.0001 else BINARY[code](a, b))
            elif code == 8:
                check(stack, 'MDL flex rule stack underflow')
                stack[-1] = -stack[-1]
            else:
                raise ValueError(f'Unsupported live MDL flex opcode {code} for descriptor {target}')
            check(math.isfinite(stack[-1]), 'Non-finite MDL flex result')
        check(len(stack) == 1, 'Invalid MDL flex rule stack result')
        return stack[0]


@dataclass
class BlinkExpression:
    path: str
    version: int
    mdl_sha: str
    source_sha: str
    controller: int
    branches: list
    deltas: dict

    @property
    def kind(self):
        kinds = {branch['kind'] for branch in self.branches}
        return next(iter(kinds)) if len(kinds) == 1 else 'mixed-flex'

    def report(self):
        h = sha256()
        for index, delta in sorted(self.deltas.items()):
            h.update(struct.pack('<4I3d', *index, *delta))
        return dict(mdl=self.path, mdlVersion=self.version, mdlSha256=self.mdl_sha,
                    blinkController=self.controller, blinkKind=self.kind, branches=self.branches,
                    displacedVertices=len(self.deltas), sourceDeltaSha256=h.hexdigest())


def read_mdl(raw, path, source_sha=''):
    def unpack(fmt, at):
        check(0 <= at <= len(raw) - struct.calcsize('<' + fmt), f'MDL field outside file: {at}')
        return struct.unpack_from('<' + fmt, raw, at)

    def integer(at):
        return unpack('i', at)[0]

    table_records = 0

    def table(count, start, stride):
        nonlocal table_records
        check(count == 0 or 0 < count <= 65536 and 0 < start <= len(raw) - count * stride,
              f'MDL table outside file: {count} at {start}, stride {stride}')
        table_records += count
        check(table_records <= MAX_TABLE_RECORDS, 'Too many MDL table records')
        return range(start, start + count * stride, stride)

    def name(record, field=0):
        at = record + integer(record + field)
        check(0 <= at < len(raw), 'MDL string outside file')
        return decode(raw[at:raw.index(0, at, min(len(raw), at + 4096))])

    check(raw[:4] == b'IDST', 'MDL magic is not IDST')
    version = integer(4) & 0xffff
    check(version in SUPPORTED_VERSIONS, f'Unsupported Source MDL version {version}')
    check(integer(76) == len(raw), 'MDL declared file size mismatch')
    nd, dp, nc, cp, nr, rp = unpack('6i', 260)
    ctrls = [(name(c, 4), unpack('2f', c + 12)) for c in table(nc, cp, 20)]
    blink = [i for i, (label, _) in enumerate(ctrls) if label.casefold() == 'blink']
    if not blink:
        return None
    check(len(blink) == 1 and ctrls[blink[0]][1] == (0, 1), 'Expected one blink controller with range 0..1')
    ranges = [bounds for _, bounds in ctrls]
    check(all(math.isfinite(a) and math.isfinite(b) and a <= b for a, b in ranges), 'Invalid MDL controller range')
    desc = [name(d) for d in table(nd, dp, 4)]
    check(not integer(152) & (1 << 21), 'Custom fixed-point MDL flex encoding is not certified')
    rules = []
    for r in table(nr, rp, 12):
        target, n, offset = unpack('3i', r)
        rules.append((target, [unpack('2i', op) for op in table(n, r + offset, 8)]))
    program = RuleProgram(rules, nd, ranges, blink[0])
    branches, deltas = [], {}
    body_count, body_offset = unpack('2i', 232)
    for bi, body in enumerate(table(body_count, body_offset, 16)):
        for mi, model in enumerate(table(integer(body + 4), body + integer(body + 12), 148)):
            eyes = defaultdict(list)
            for eye in table(integer(model + 100), model + integer(model + 104), 172):
                for side in (0, 1):
                    inputs = unpack('3i', eye + 68 + 12 * side)
                    output = integer(eye + 116 + 4 * side)
                    check(all(0 <= d < nd for d in (*inputs, output)), 'Invalid MDL eyeball flex descriptor')
                    eyes[output].append((inputs, unpack('3f', eye + 92 + 12 * side)))

            def drives(fd):
                if fd in eyes:
                    return any(program.reads_blink(x) for indices, _ in eyes[fd] for x in indices)
                return program.reads_blink(fd)

            def value(fd):
                if fd not in eyes:
                    return program.weights(fd)
                # Traditional non-FACS eyelids: for the neutral gaze, map
                # lowerer/neutral/raiser results to the output height before the mesh ramp.
                rows = []
                for indices, heights in eyes[fd]:
                    check(all(math.isfinite(x) for x in heights), 'Invalid MDL eyelid target heights')
                    values = [program.weights(x) for x in indices]
                    rows.append(tuple(sum(h * v for h, v in zip(heights, axis)) for axis in zip(*values)))
                check(all(row == rows[0] for row in rows), 'Ambiguous MDL eyeball output')
                return rows[0]

            for xi, mesh in enumerate(table(integer(model + 72), model + integer(model + 76), 116)):
                vertices = integer(mesh + 8)
                for fi, flex in enumerate(table(integer(mesh + 16), mesh + integer(mesh + 20), 60)):
                    fd, count, offset, partner = integer(flex), *unpack('3i', flex + 20)
                    check(0 <= fd < nd and 0 <= partner < nd, 'Invalid MDL mesh flex descriptor')
                    pair = partner != 0
                    if not count or not (drives(fd) or pair and drives(partner)):
                        continue
                    targets = unpack('4f', flex + 4)
                    check(all(math.isfinite(t) for t in targets) and tuple(sorted(targets)) == targets,
                          'Invalid MDL flex target interval')
                    w = tuple(flex_weight(v, targets) for v in value(fd))
                    p = tuple(flex_weight(v, targets) for v in value(partner)) if pair else w
                    if w[0] == w[1] and p[0] == p[1]:
                        continue
                    encoding = raw[flex + 32]
                    check(encoding in (0, 1), 'Unsupported MDL vertex delta type')
                    used = set()
                    nonzero = 0
                    for pos in table(count, flex + offset, 16 + 2 * encoding):
                        vertex, _, side, dx, dy, dz = unpack('HBB3e', pos)
                        check(vertex < vertices and vertex not in used, 'Invalid/duplicate MDL mesh vertex')
                        check(all(math.isfinite(v) for v in (dx, dy, dz)), 'Non-finite MDL vertex delta')
                        used.add(vertex)
                        change = blend_pair(w[1], p[1], side) - blend_pair(w[0], p[0], side)
                        if change and (dx or dy or dz):
                            key = (bi, mi, xi, vertex)
                            before = deltas.get(key, (0, 0, 0))
                            deltas[key] = tuple(a + change * v for a, v in zip(before, (dx, dy, dz)))
                            nonzero += 1
                    if nonzero:
                        driver = 'eyelid' if fd in eyes or pair and partner in eyes else 'rule'
                        kind = 'eyelid' if driver == 'eyelid' else 'direct-flex'
                        # No version, descriptor index or filename is part of the classification.
                        # Both live targets must be distinct unnamed eyeball outputs.
                        if (pair and fd != partner and fd in eyes and partner in eyes
                                and not desc[fd] and not desc[partner] and w[0] != w[1] and p[0] != p[1]):
                            kind = ANONYMOUS_EYELID_PAIR
                        branches.append(dict(location=(bi, mi, xi, fi), target=fd, name=desc[fd],
                                             partner=partner if pair else None, partnerName=desc[partner] if pair else None,
                                             driver=driver, kind=kind,
                                             interval=targets, primaryWeights=w, partnerWeights=p if pair else None,
                                             deltaRecords=nonzero))
    deltas = {k: v for k, v in deltas.items() if any(v)}
    check(deltas, 'MDL blink controller has no live mesh position delta')
    return BlinkExpression(path, version, sha256(raw).hexdigest(), source_sha, blink[0], branches, deltas)
