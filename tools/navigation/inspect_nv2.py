#!/usr/bin/env python3
"""Read-only, independent NV2 BSP audit. Supply local assets; no game files are copied."""
import argparse
import collections
import hashlib
import json
import math
import pathlib
import struct


def inspect(path):
    data = pathlib.Path(path).read_bytes()
    endian = '<' if struct.unpack_from('<H', data)[0] & 0xff00 == 0x500 else '>'
    def read(fmt, offset):
        return struct.unpack_from(endian + fmt, data, offset)
    groups = []
    def walk(start, end, parent=None, depth=0):
        if depth > 64:
            raise ValueError('Excessive nesting')
        while start < end and any(data[start:end]):
            kind = data[start:start+4].decode('ascii')
            size, = read('I', start + 4)
            payload = start + 16
            stop = payload + size
            if stop > end or size < 0:
                raise ValueError('Invalid chunk bounds')
            if kind == 'GROP':
                child_count, child_type = read('HH', payload + 12)
                first_id, group_id = read('II', payload + 16)
                exports, = read('H', payload + 32)
                routes, = read('H', payload + 40)
                group = dict(offset=start, group_id=group_id, first_node_id=first_id,
                             child_type=child_type, child_count=child_count, exports=exports, routes=routes)
                groups.append(group)
                nested = payload + ((48 + exports * 16 + routes * 24 + 15) & ~15)
                walk(nested, stop, group, depth + 1)
            elif kind == 'BSPN':
                if parent is None:
                    raise ValueError('BSPN without group context')
                _, count, planes, indices, _ = read('IIIII', payload)
                cells, portal_count, quad_count = [], 0, 0
                flags = collections.Counter()
                cell_flags = collections.Counter()
                leaf_ids = []
                invalid_branches = []
                for index in range(count):
                    a, b, nx, ny, nz, d, leaf = read('hhffffi', payload + planes + index * 24)
                    if leaf >= 0:
                        leaf_ids.append(leaf)
                    elif not (0 <= a < count and 0 <= b < count):
                        invalid_branches.append([index, a, b, leaf])
                min_point = [math.inf] * 3
                max_point = [-math.inf] * 3
                for index in range(parent['child_count']):
                    block, = read('I', payload + indices + index * 4)
                    block += payload
                    cflags, n = read('II', block)
                    cell_flags[f'{cflags:08X}'] += 1
                    portal_count += n
                    if block + 12 + n * 44 > stop:
                        raise ValueError('Invalid portal table')
                    cells.append(n)
                    for record in range(n):
                        target, flag, attr, x, y, z, dx, dy, dz, w, h = read('IIIffffffff', block + 12 + record * 44)
                        flags[f'{flag:08X}'] += 1
                        bottom = -1000 if flag & (1 << 19) else -750 if flag & (1 << 18) else 0
                        if (all(math.isfinite(v) for v in [x, y, z, dx, dy, dz, w, h]) and w > 0 and h > bottom
                                and dx*dx + dz*dz >= 1e-12 and not flag & 0x08008000):
                            quad_count += 1
                            for point in [(x-w*dz, y+bottom, z+w*dx), (x+w*dz, y+h, z-w*dx)]:
                                min_point = [min(a, b) for a, b in zip(min_point, point)]
                                max_point = [max(a, b) for a, b in zip(max_point, point)]
                parent.update(bsp_offset=start, planes=count, cells=len(cells), portal_records=portal_count,
                              finite_portal_quads=quad_count, empty_cells=cells.count(0),
                              cell_flags=dict(cell_flags), portal_flags=dict(flags),
                              leaf_id_range=[min(leaf_ids), max(leaf_ids)] if leaf_ids else None,
                              invalid_branches=invalid_branches[:10],
                              portal_bounds=[min_point, max_point] if quad_count else None)
            start = stop
    walk(16, len(data))
    return dict(file=pathlib.Path(path).name, bytes=len(data), sha256=hashlib.sha256(data).hexdigest(),
                version=f'{read("H", 0)[0]:04X}', endian=endian, groups=groups,
                cells=sum(g.get('cells', 0) for g in groups),
                portal_records=sum(g.get('portal_records', 0) for g in groups),
                finite_portal_quads=sum(g.get('finite_portal_quads', 0) for g in groups))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('files', nargs='+')
    parser.add_argument('--output', type=pathlib.Path)
    args = parser.parse_args()
    reports = [inspect(path) for path in args.files]
    text = json.dumps(reports, indent=2, allow_nan=False) + '\n'
    if args.output:
        args.output.write_text(text)
    else:
        print(text, end='')
