# NV2 format contract and current capabilities

Verified 2026-09-07 against the live GhidrAssist target `mgs4_dump.exe`,
x86-64, image base `0x7FF720090000`, and local PC pseudocode. The local
`/mnt/0E88FF7D88FF619F/RE/mgs4/mgs4_dump.exe` is SHA-256
`89657438d853d6d6bc81f77c619297e84ff0fcc1578acc37ab5e217b3b232e2b`.
The Ghidra program name/base were checked; its database was not modified.

This documents a supported **inspection/query subset**, not a complete NV2
compiler contract. There are no recovered symbol names in the PC executable.

## Container and group layout

Offsets below are relative to the named record, unless specified otherwise.

| Record | Fields | Evidence / confidence |
| --- | --- | --- |
| File header, 16 bytes | `u16 version`, `u16 flags`, `u32 payload size`, two reserved words | Parser, both corpus samples; high |
| Chunk header, 16 bytes | FourCC bytes, payload byte count, two reserved words | RVA `45DB80`; high |
| GROP payload, 48 bytes | child count/type at `+0x0C/+0x0E`; first node ID at `+0x10`; group ID at `+0x14`; exports count/offset at `+0x20/+0x24`; routes count/offset at `+0x28/+0x2C` | RVAs `4731A0`, `473220`, loader; high for fields used |
| GROP exports, 16 bytes | two ID words, flag word, attribute word | Layout verified; cross-group ID bit interpretation remains incomplete |
| GROP routes, 24 bytes | flags, u16 node count, u16 prefix count, four unresolved serialized pointer words | RVA `45DB80`; high for shape, partial-table count |

Group export/route offsets are relative to the group payload. Nested chunks
start after the 16-byte aligned group header and tables. Parent groups in both
samples use child type 0; BSP groups use **child type 2**. The former synthetic
child type 7 fixture was not evidence of a supported primitive.

`DTBL` contains u16 values, `RFLG` bytes, `RNOD`/`RREF` u32 words, and `RIDX`
u16 values. The loader assigns successive chunks to eligible route records.
For `n` nodes, a full route table has `n*(n-1)/2` pairs. Route flag `0x100000`
removes the trailing `(n-prefix)*(n-prefix-1)/2` pairs. These shapes do not
establish distance metrics, disabled-route semantics, or a compiler.

FourCC bytes and RFLG bytes are never reversed. SAFT records remain
little-endian for version `>=0x050C`; earlier SAFT records follow file endian.
Unknown chunk payloads survive same-endian saves. Cross-endian conversion
rejects unknown chunk layouts.

## BSP layout

The dispatcher at RVA `45DB80` sends BSPN to the same swap routine regardless
of version; SAFT has a separate version rule. The supported visualization
versions are the independently inspected **0x050A and 0x050C**, child type 2.
Other version-5 containers remain inspectable, with geometry unsupported.

| Structure | Layout | Evidence |
| --- | --- | --- |
| BSPN header, 20 bytes | unknown first word; plane count at +4; plane/index offsets at +8/+12; data-end word at +16 | Swap RVA `46C9F0` |
| Plane, 24 bytes | signed i16 positive/negative child indices; float3 normal at +4; float plane distance at +16; signed leaf ID at +20 | Lookup RVA `4745D0` |
| Block index | one u32 payload-relative block offset per group child | RVAs `46C9F0`, `4731A0` |
| Cell block, 12 bytes | flags; record count; **four opaque bytes** | Swap processes first two words only; +8 preserved byte-for-byte |
| Link record, 44 bytes | destination ID +0; flags +4; attributes +8; position float3 +12; direction float3 +24; half width +36; upper height +40 | RVAs `472DD0`, `472E00`, `472E60`, `472EC0`, `473130`, `4737A0` |

BSP plane/index/block offsets are relative to the BSPN payload. Records start
at **block + 0x0C**, not +8. Leading record words are **not vertex indices**.
The parser retains block, plane and link offsets and never substitutes invented
corners for invalid data. The eleven link words are endian-swapped. The third
block-header word is not.

The global node ID resolves a block by subtracting the group's first-node ID;
a plane leaf ID indexes that group's block index directly. A cell's flags
containing `0x100` cause the outer position query to reject it (`4732D0`).

## Verified geometry and queries

For position `p`, direction `d` and half width `w`, horizontal segment endpoints
are:

```
a = (p.x - w*d.z, p.y, p.z + w*d.x)
b = (p.x + w*d.z, p.y, p.z - w*d.x)
```

This arithmetic was checked against live **disassembly** of RVA `472EC0`.
The unexplained SIMD fourth-component temporary is not used as geometry.
Directions are not normalized by the segment decoder; the runtime multiplication
is preserved. Direction arrows are clearly editor glyphs with an arbitrary
visual length, not authored extents.

Movement testing at `4737A0` compares local lateral displacement against `±w`
and vertical displacement against the stored upper height. The ordinary lower
height is 0; flag bit 18 changes it to -750 and bit 19 overrides it to -1000.
Constants were read from the live binary (`0x18443A0` and `0x1665400` RVAs).
Flags `0x08008000` bypass lateral bounds: finite quads for them are unsupported,
although their authored segments remain inspectable. Nonfinite values,
nonpositive widths, zero horizontal directions and invalid heights are retained
as raw fields, not repaired. Orange segments distinguish flag bit 1; this is
**not** a claim that this bit means an impassable link.

BSP lookup starts at plane record 0. A nonnegative leaf ID terminates lookup.
Otherwise evaluate `normal · position - distance`: above +0.01 choose the
positive child, below -0.01 choose the negative child. Inside the tolerance
band the native routine tries the positive child first. The actual ±0.01
constants were read at RVAs `0x1664B20`/`0x180F8DC`. Invalid indices/cycles and
nonfinite planes produce diagnostics/exceptions in offline queries instead of
unbounded traversal.

The editor renders segments and optional vertical portal extents. Bounds are
**portal bounds**, nullable for empty/unknown geometry. They do not define a
finite cell or a navigable floor. Cell surfaces, arbitrary triangle painting,
and finite-cell reconstruction remain unsupported. “Locate in NV2” reports
static per-group BSP membership; it does not establish traversability or
physical clearance.

## Corpus evidence

[Machine-readable manifest](navigation-corpus.json) is produced by the
independent [inspection utility](../../tools/navigation/inspect_nv2.py).
It contains hashes, child types, cell/plane/link counts, flags and bounds,
without copying game assets into the repository. Its coordinate calculations
use Python double precision; small differences from runtime float rounding
are expected.

| Sample | Version / endian | BSP groups | Cells | Link records | Finite quads |
| --- | --- | ---: | ---: | ---: | ---: |
| Arcade N004A | 050C / LE | 11 | 7,929 | 32,812 | 32,786 |
| Vanilla c88316 | 050A / BE | 1 | 492 | 2,602 | 2,602 |

**32,812 was a link-record count, never a triangle count.** Plane leaf ranges
match the respective block counts in these samples. The synthetic fixtures
encode LE and BE independently and cover portal endpoints, metadata, stacked
floor lookup, tolerance, empty cells, malformed branches and unknown chunks.
No assertion promotes a cross-group raw ID into proven routing semantics.

## Authoring dependency gates

| Edit | Known dependencies | Current capability |
| --- | --- | --- |
| Unchanged save / Save As | Preserve entire source byte sequence | Supported |
| Explicit endian conversion | Known numeric fields, byte payload exceptions | Converter API supported; unknown chunks rejected |
| Flags / attributes | Native setter `473130` writes link metadata, but route/safety consumers are not fully audited | Read-only; a short setter is insufficient proof of independence |
| Position, direction, width, height | BSP, portal tests, potential route/safety dependencies | Read-only |
| Cell/group/link creation or deletion | BSP rebuild, ID remaps, exports, RNOD/RREF/RIDX, DTBL/RFLG, SBLK/SAFT | Unsupported; compiler milestone remains open |

Before enabling NV2 edits, finish route chunk assignment/ID encoding, the native
distance and rounding policy, route flag semantics and SBLK/SAFT dependencies.
The PC RNOD swap-cache bug belongs to runtime integration and is not fixed by
asset serialization. GUI screenshots and successful conversion do not establish
working enemy navigation in-game.
