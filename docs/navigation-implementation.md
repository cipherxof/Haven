# Navigation implementation status

Implemented 2026-09-07. This is a supported subset of [the authoring plan](plan.md),
not completion of P0–P6. In particular, NV2 authoring remains disabled until its
route and safety dependencies can be rebuilt correctly.

## Using the editor

Open a stage folder or GEOM. Navigation discovery uses that asset's containing
directory/archive and exact companion stems. When several candidates remain,
select a document in the Navigation panel and press **Open**. Opening a compatible
companion retains the other format. Dirty documents prevent replacement until
saved or explicitly discarded.

Enable **Nav**, then use the independent ZON, NV2, portal extent and group-bound
toggles. The outline exposes ZON zones/nodes and NV2 groups/cells/links. Select
objects in the outline or viewport; **Focus** frames the selected object's bounds.
**Isolate**, **All**, and base-Y limits help inspect stacked floors. Height limits
use the authored node/portal base position, not intersection with its full volume.
Group-bound boxes are hidden while a height/isolation filter is active.

The ZON graph is drawn over the 3D view at a fixed screen size (`NavigationGraph`,
`NavigationGraphView`, `Views/NavigationOverlay`). Links are drawn and counted once
per pair. When the camera stops, a ray test against the visible models fades nodes
and links behind walls (`NavigationSight`). The legend lists the zones; choosing one
highlights it. Node numbers appear where there is space, and always on the selected
node. Only NV2 data is still geometry in the scene (`NavigationSceneBuilder`), and
the scene is dimmed while the Navigation mode is on.

For a ZON node, edit position/size and apply, or drag the selected node in the
viewport. Position changes preserve authored link weights. Drag previews do not
modify the document; cancel restores the original and release records one edit.
Specify the target node's array slot and an authored distance to connect/change a
link. Reciprocal changes are explicit. Disconnect regenerates the affected
zone's entire pair-cost table. **Preview route** replays stored-cost next hops;
**Locate in NV2** reports static BSP membership, not physical clearance.

**Save** writes dirty navigation documents; the map save action includes them.
**Save As** writes the selected document to a new loose file and retargets its
session. Existing destination files are rejected. **Export LE/BE** creates a new
converted copy while preserving format version and the current save checkpoint.
Normal saves retain source endian/version. Closing the application with dirty
navigation is blocked with a save/discard message.

## Supported operations and limits

| Area | Supported | Limits |
| --- | --- | --- |
| ZON fields | Position and nonnegative authored size; preserved unknown bytes | Size boxes visualize authored values; utility volume semantics are not fully established |
| ZON links | Connect, change weight, disconnect; full cost regeneration | At most 256 nodes and 12 links per node; IDs must match slots; positive weights, zero active flags, complete pair table, connected graph and equal shortest costs in both directions |
| ZON structure | Fixed-layout writer with validation and byte preservation | No node/zone add/delete/duplicate, serialized ID/hash editing or opaque relocation |
| NV2 inspection | 050A/050C type-2 BSP planes, cells, portal metadata, segments, optional extents, membership queries | Other primitives/versions remain raw inspection; invalid fields are preserved; finite cell surfaces are not reconstructed |
| NV2 authoring | Exact unchanged save/Save As and guarded endian export | All property and topology edits remain disabled; no BSP/route/safety compiler |
| Persistence | Physical files and existing QAR/DAR entries; external-change checks; temporary-file replacement | New archive entry creation is unsupported; multiple documents save sequentially rather than atomically together |
| History | Atomic supported edits, undo/redo, byte-based saved checkpoints | Closing a document removes only its owned history entries |

The ZON writer rejects unrepresentable disconnected/asymmetric cost tables rather
than inventing a sentinel or silently changing distance policy. No-op saves are
byte-exact. Edits preserve inactive slots, opaque bytes and padding; output is
reparsed before replacement. Archive updates serialize access across catalog
instances and reread the latest archive, preserving unrelated entries and updates.
Save failures retain dirty state; a saved snapshot cannot mark later edits clean.

[NV2 format evidence](formats/nv2.md) lists verified offsets, RVAs, endian rules,
unsupported geometry and the authoring dependency matrix. The former record-as-
triangle interpretation has been removed. N004A has **32,812 link records**, not
32,812 authored triangles. Remaining work includes cross-group ID encoding,
route metrics/flags, SBLK/SAFT dependencies, structural ZON references and runtime
confirmation. The PC RNOD swap-cache defect is a runtime integration issue.

## Validation recorded

- Solution build: **0 warnings, 0 errors**.
- Full non-corpus suite: **240 passed**, none skipped. Covers independent LE/BE
  fixtures, malformed input, geometry/lookup, byte preservation, graph rejection,
  history/save races, external changes, archive updates, lifecycle, picking and caching.
- Navigation corpus: **4 passed**, none skipped. Includes conversion corpus and
  N004A's 90↔84 removal on a temporary copy: 198 nodes, 650→648 links and 19,503
  rebuilt costs, each checked against independent Dijkstra and stored-cost replay.
- Live Avalonia/OpenGL GUI: numeric edit/undo/redo and viewport picking/drag
  preview/cancel/commit/undo passed for N004A and vanilla s04a10l. Source bytes
  were restored in memory and original game files were not saved.
- N004A 050C and vanilla c88316 050A portal captures were inspected against GEOM
  wireframe. These demonstrate rendered alignment at selected locations, not
  complete spatial validation or game traversal.

Representative captures:

| Arcade N004A selected portal | Vanilla c88316 selected portal |
| --- | --- |
| ![Arcade portal with GEOM overlay](formats/evidence/n004a-portal.png) | ![Vanilla portal with GEOM overlay](formats/evidence/c88316-portal.png) |

The captures predate the final LE/BE export buttons. Reproduction commands and
fixture paths are in [navigation tools](../tools/navigation/README.md). Gameplay,
GCX reference resolution, collision clearance checks and formal performance
benchmarks remain unperformed. Automated checks do not establish working enemy
navigation after an export.
