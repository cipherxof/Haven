# Finish ZON/NV2 support in the Map Editor

Updated: 2026-09-07. Status: **partially implemented**. The supported workflow,
acceptance evidence and remaining limitations are recorded in
[navigation implementation](navigation-implementation.md). The format contract is
in [NV2 evidence](formats/nv2.md).

| Milestone | Implemented | Still required for the original exit criteria |
| --- | --- | --- |
| P0 | Verified BSP lookup and portal fields, independent LE/BE fixtures, corrected parser/geometry, corpus manifest | Finite cell boundaries, cross-group routing, route metrics/flags and safety dependencies |
| P1 | Sessions, deterministic companions, generation guards, dirty checkpoints, external-change detection, failure-safe physical/QAR/DAR saves | Multiple document saves are sequential, not one archive transaction; each replacement rereads the archive under a shared lock |
| P2 | Portal segments/extents/arrows, ZON glyphs/size boxes, picking, outline/inspector, focus/isolation/height filters, background builds and NV2 display cache | Verified finite cell surfaces, complete volume semantics and formal performance measurements |
| P3 | Position/size edits and drag, explicit weighted connect/disconnect, all-pairs cost rebuild, route replay, fixed-layout writer, undo/redo, N004A 90↔84 test | Structural node/zone operations, hash/reference editing, opaque relocation and unreachable sentinel semantics |
| P4 | Lossless NV2 inspection/save/export, documented dependency gates | NV2 property authoring and edited-field writer remain disabled |
| P5 | Offline BSP membership and portal geometry queries | Geometry/topology authoring and BSP/route/safety compiler |
| P6 | GUI checks on Arcade and vanilla assets, reproducible tools and documented capabilities | Cross-resource reference/collision diagnostics and controlled gameplay validation |

Final checks: solution build **0 warnings/errors**, full non-corpus suite
**240 passed**, navigation corpus **4 passed**. Live GUI numeric edits, picking,
drag preview/cancel/commit and undo passed on Arcade and vanilla ZON assets.
NV2 portals were visually inspected on Arcade 050C and vanilla 050A assets.
No original game asset was saved and no gameplay test was performed.

The remaining sections retain the original requirements and baseline findings;
they are not claims that the full plan is complete.

The requested scope includes **viewing, inspection, editing, undo/redo, and
saving both formats**. Existing navigation code is a starting point. The first
blocking issue is the NV2 geometry interpretation; adding an editor on top of
the current triangle view would make incorrect data editable.

## 1. Original implementation baseline and gaps

| Area | Present in the worktree | Remaining work |
| --- | --- | --- |
| ZON format | Typed zones/nodes/links/costs, endian conversion | Editable document, validation, real writer, cost regeneration |
| NV2 format | Chunk tree, endian conversion, group/export views, speculative triangles | Correct BSP/cell/link semantics, editable document, writer and dependent-data compiler |
| Rendering | Navigation layer, ZON markers/links, NV2 mesh/group boxes | Replace speculative geometry, volumes/portals, picking, filters, selected-object bounds |
| Loading | Stage discovery and file-open routing | Companion retention, deterministic stage pairing, stale-load protection |
| UI | Nav/NV2 toggles, zone selector, summary | Outline, inspector, manipulation, dirty state, save integration |
| Tests | Conversion and scene-builder tests | Independent semantic fixtures, editing/save tests, lifecycle and visual/runtime validation |

Concrete defects and limitations found during this review:

- `Nv2File.Parser.ParseBsp` interprets the first three words of every `0x2C`
  record as indices into positions from the same block. `ResolveCorner` replaces
  invalid references with the record's own position. This can manufacture
  degenerate or unrelated triangles while reporting a successful load.
- `NavigationSceneBuilderTests` builds its NV2 fixture around that same
  assumption. Passing it does not validate the format.
- `LoadNavigationFileAsync` passes null for the companion format into
  `SetNavigationFiles`, clearing the companion while retaining its filename field.
- Discovery selects the first ranked file of each extension independently. It
  can combine unrelated assets in a workspace containing multiple stages.
- Navigation loading has no document-level generation check before publishing
  results. A late load can replace newer workspace state.
- Zone selection dims other zones, but `FocusNavigation` frames all navigation
  models, including NV2 and dimmed zones.
- Both `ToArray` implementations clone original bytes and apply endian changes;
  they are converters, not writers for modified typed objects.
- Scene building runs in the view model after background parsing. NV2 models
  are rebuilt on zone changes even though their geometry has not changed.

Preserve existing staged and unstaged code while implementing this plan.

## 2. Format evidence and corrections

### ZON

The handoff and parser agree on the `0x10` file header, `0x14` zone records,
`0x84` node records, twelve `0x08` link slots, position at `+0x6C`, and size at
`+0x78`. Arcade version is `0x00030D40`; MGS4 conversion uses `0x00030D41`.
Keep node identity, array order, zone identity, and hashes distinct. Verify how
the runtime indexes nodes/costs before implementing structural edits.

For supported movement graphs, costs are stored once per unordered pair:

```text
index(a, b, n) = a * (2*n - a - 1) / 2 + (b - a - 1), a < b
next-hop score = outgoing-link distance + stored cost(destination, goal)
```

Any connectivity or distance change requires complete regeneration of the
affected movement graph's table. Position edits must explicitly choose whether
to preserve authored weights or recompute incident distances using a verified
distance/rounding policy. Never silently substitute Euclidean weights.

ZON also contains unlinked BF-map and utility volumes. Render their sizes and
preserve their data; do not impose movement-graph cost rules on all utility zones.

### NV2: the old triangle claim is withdrawn

Live Ghidra target during this review: `mgs4_dump.exe`, x86-64, image base
`0x7FF720090000`. Descriptions below are interpretations of `FUN_*` functions,
not recovered symbol names:

| Address / RVA | Observed evidence |
| --- | --- |
| `7FF7204EDB80` / `45DB80` | Chunk dispatcher compares `0x4253504E` (BSPN) and calls the BSP swap routine; also located in local pseudocode |
| `7FF7204FC9F0` / `46C9F0` | Swaps BSP plane records, group-sized block index, two block-header words, and eleven words per record |
| `7FF7205031A0` / `4731A0` | Resolves a node's block through its group's BSP block index and node-ID range |
| `7FF720502DD0` / `472DD0` | Returns `block + 0x0C + recordIndex * 0x2C` |
| `7FF7205037A0` / `4737A0` | Tests movement against record flags, position, horizontal direction, lateral extent, and vertical extent |

The last routine reads the second leading word as flags, not a vertex index.
Position accesses map to record-relative `+0x0C..+0x14`; direction accesses to
`+0x18..+0x20`; lateral and vertical limits to `+0x24` and `+0x28`. The older
DWARF `NV2_LINK` is `{ node_id, flag, attr }`, supporting the interpretation of
the leading twelve bytes as link metadata. Exact ID/attribute semantics,
flag-dependent geometry, and supported variants still require the P0 audit.

Useful next targets in local PC pseudocode are `7FF720502E00` (position),
`7FF720502E60` (direction), `7FF720502EC0` (segment endpoints),
`7FF720503130` (writes the first twelve record bytes), `7FF720504520`
(nearest segment position), and `7FF7205045D0` (BSP lookup). Confirm ambiguous
arithmetic against disassembly, especially SIMD temporaries and leaf conventions.

Consequences:

- Treat these as BSP navigation cells and link/portal records pending the
  remaining audit. A record count is **not a triangle count**.
- The old N004A figure of 32,812 must be re-audited as a block-record count.
  It is not an acceptance target for triangle rendering.
- The actual block record base is `+0x0C`, not the old plan's implied `+0x08`.
  Preserve the third header word until its meaning is established.
- The older `NV2_NODE_TRIANGLE` type does not establish the current BSPN layout.
  Support a distinct triangle primitive only if an actual variant proves its
  existence and encoding.
- Plausible coordinates do not prove correct geometry. Derive group bounds from
  verified primitives, with explicit empty/unknown bounds rather than an origin box.

Keep existing conversion guarantees: FourCC bytes unchanged, RFLG byte payloads
unchanged by endian conversion, and SAFT payload little-endian for version
`>= 0x050C`. Unknown chunks remain preservable for unchanged saves; cross-endian
conversion remains blocked when their numeric layout is unknown.

## 3. Intended editor behavior and architecture

Introduce `Editors/Navigation/` with `ZonDocumentSession`, `Nv2DocumentSession`,
and `NavigationSceneController`. Follow existing GEOM/LIT sessions for workspace
I/O; reuse `Services/EditHistory.cs` and `Rendering/MapManipulationController.cs`.
Keep parsing, validation, cost generation and serialization independent of the UI.

Each document owns its `WorkspacePath`, source bytes, endian/version, editable
model, revision, save checkpoint, diagnostics and stable editor IDs. Serialized
IDs are separate from editor IDs so reindexing does not invalidate selection or
undo history. Derive supported edit capabilities from the decoded format.

Use selection identity `(document, zone/group, node/cell/link)` and per-batch
primitive-to-entity maps for picking. Retain merged rendering instead of creating
thousands of individual models. Invalid records remain inspectable with source
offsets and diagnostics.

The completed workflow provides:

- A Navigation outline of documents, ZON zones/nodes, and NV2 groups/cells/links;
  an inspector for verified fields and hexadecimal unknowns.
- Independent ZON, NV2 cell, portal/link and group-bound visibility; isolate/all,
  floor/height filtering, and explicit focus-on-selection.
- Viewport/outline selection, direction arrows, selected bounds, and collision
  overlays that make stacked floors distinguishable.
- Numeric edits and supported viewport handles; add/duplicate/delete and
  connect/disconnect commands with undo/redo. Preserve unknown flag bits.
- Per-document dirty state, Save/Save As, explicit conversion, and validation
  results that select the relevant entity.

Ordinary saves preserve source endian/version. Conversion is a separate action.
No-op saves must be byte-exact, including padding and opaque sections. Edited
saves serialize the edited model, rebuild required data, and reparse/validate
output before replacing the workspace file or archive entry.

## 4. Ordered implementation milestones

### P0 — Verify the NV2 schema and establish independent fixtures

**Depends on:** nothing. **Blocks:** correct NV2 visualization and authoring.

1. Record binary identity/hash and verified layouts in `docs/formats/nv2.md`:
   function RVAs, field offsets, pointer bases, alignment, group/child types,
   sentinel values, version differences, and confidence for each interpretation.
2. Trace BSP lookup/consumers to establish branch indices, leaf IDs, plane
   equations/tolerances, cell boundaries and link destinations. Resolve block
   headers, link flags/attributes, direction, width and height rules.
3. Decode GROP exports and RNOD/RREF/RIDX/DTBL/RFLG relationships, including
   partial distance tables and cross-group references. Determine how SBLK/SAFT
   relate to edited cells and links.
4. Replace `Nv2NavTriangle`/`ResolveCorner` with verified views of groups, BSP
   nodes, cells and portals. Retain source offsets/raw fields. Separate container
   parsing from geometry decoding so unsupported primitives still permit
   inspection and otherwise supported conversion.
5. Create small independent fixtures with explicit expected geometry/queries:
   two connected cells, blocked link, cross-group link, stacked floors and
   disconnected cells. Include LE/BE pairs and malformed cases.
6. Audit N004A and vanilla samples for counts, identities and bounds. Keep
   manifests and reproducible inspection utilities in the repository; use local
   corpus paths/environment variables for game assets.

**Exit:** fields needed to visualize/edit the supported BSP variant have an
evidence-backed meaning. Nontrivial cell/portal geometry and position lookup
match independent calculations. Unknown primitives stay visibly unsupported;
keep their capability milestone open rather than guessing or dropping data.

### P1 — Document lifecycle, loading and save infrastructure

**Depends on:** existing parsers; can proceed before P0 completes.

1. Extract navigation state into the sessions/controller. Track full paths and
   workspace identity instead of filenames alone.
2. Match discovery to the active GEOM/stage and containing directory/archive.
   Prefer exact companion stems. For hashed/multiple candidates, expose a
   document selector instead of silently selecting an unrelated first result.
3. Opening one format replaces that document and retains a compatible companion.
   Stage changes clear old documents, selection and history. Honor unsaved
   changes through the editor's dirty-document flow before replacement.
4. Use cancellation and load generations at every publish point, including
   discovery and disposal. An explicit load failure retains the current valid
   document and reports the failed path.
5. Track save checkpoints, including undo back to saved state. Saving a snapshot
   while newer edits arrive must not mark newer content clean. Detect externally
   changed source files before overwrite.
6. Prepare/validate bytes before I/O; retain dirty state on failure. Add a
   failure-safe replacement path through the workspace abstraction for physical
   files and QAR/DAR entries. The current `WorkspaceCatalog.Replace` directly
   writes physical files. Batch changes within the same archive so saving both
   documents cannot overwrite each other's update.

**Exit:** formats coexist; rapid stage switching cannot publish stale data;
no-op saves preserve bytes; failed saves/reloads retain recoverable edits.

### P2 — Correct rendering, selection and inspection

**Depends on:** P0 for NV2; P1 for document identity.

1. Keep ZON batching; add node-size volumes, direction indication, and diagnostics
   for duplicate IDs, invalid targets and zero-length links. Confirm size
   semantics before presenting utility volumes as exact extents.
2. Render verified NV2 portal segments/quads and directions. Render cell surfaces
   only from verified BSP reconstruction: traverse root-to-leaf plane constraints
   and clip against proven finite bounds/floor rules. Label artificial debug
   clipping bounds and never promote them into authored geometry.
3. Derive group bounds from verified geometry independently of visibility. Add
   fill/wire/portal filters; verify transparency, winding, depth behavior and
   GEOM coordinate alignment.
4. Add picking maps, outline and inspector. Focus the selected zone/cell/portal
   using its own bounds instead of all dimmed navigation models.
5. Cache geometry by document revision/group. Build CPU meshes off the UI thread,
   attach scene changes on the UI thread, and discard stale builds. ZON selection
   or color changes must not rebuild all NV2 geometry.

**Exit:** N004A and a vanilla stage show meaningful cells/portals at the correct
floors; picking resolves to source entities; no fabricated triangles are reported
as navigation surfaces. Capture representative viewport evidence.

### P3 — ZON editing, cost regeneration and serialization

**Depends on:** P1 and ZON portions of P2.

1. Add editable zones/nodes/links and snapshots for history. Support position,
   size, hash and known flags; add/delete/duplicate nodes/zones; connect/disconnect
   links. Make reciprocal-link creation explicit and render existing one-way links.
2. Enforce twelve-link capacity, byte-sized destinations, node/zone field limits,
   and count/offset overflow checks. Confirm reserved IDs and whether destinations
   address IDs or array slots. Remap all affected links/table entries consistently.
3. Preserve external-facing hashes by default. Before deletion/rename/reindex,
   show resolvable GCX/GEOM references and unresolved references. Do not rewrite
   unrelated scenario procedures as a side effect of a navigation edit.
4. Implement `ZonGraphValidator` and `ZonCostBuilder` with checked wide arithmetic,
   confirmed unreachable sentinels and deterministic output. Validate duplicate/
   dangling links, connectivity, stored costs and native next-hop progress.
   Separate graph validity from physical clearance.
5. Rebuild all pair costs after topology/weight changes. A single stored value
   represents both directions: do not silently collapse unequal directed shortest
   paths. Until native asymmetric rules are established, reject edits requiring
   unrepresentable tables while retaining inspection/no-op save of existing data.
6. Implement a real writer with computed counts, offsets and declared size.
   Preserve untouched bytes, inactive slots, padding and opaque data where
   possible. Structural changes may relocate opaque sections only after proving
   relocation safety; otherwise block that structural save with a precise reason.
7. Add start/goal route preview comparing native stored-cost next hops with
   independent shortest paths. Allow explicit floor/node selection so elevated
   positions do not silently choose another layer.

**Exit:** move/connect/delete, undo/redo, save/reopen preserve the intended graph.
Independent Dijkstra/Floyd-Warshall validates every affected cost; native next-hop
replay reaches reachable goals without loops. Reproduce N004A's `90 <-> 84`
removal as a fixture operation, not a hardcoded editor correction.

### P4 — NV2 property editing and lossless writer

**Depends on:** P0–P2. This is an intermediate authoring milestone.

1. Introduce editable groups, cells, portals, exports and route records with
   stable editor identity and preservation of raw fields/unknown bits.
2. Build an edit dependency matrix from P0: which fields affect BSP lookup,
   geometry, bounds, IDs, route distances, route flags and safety data. Classify
   edits by actual dependencies, not by their byte size.
3. Enable verified property edits only when all affected data can be rebuilt or
   proven unchanged. Initially this may be a narrow set of attributes/flags.
   Position, width and direction changes must not bypass spatial validation.
4. Implement field-aware serialization and relocation for known chunks,
   preserving order/reserved bytes and mixed-endian rules. Reparse output and
   compare it to the edited snapshot before replacement.
5. Validate link/export targets, route membership and table shapes. Do not
   serialize invented repair defaults for malformed fields the user did not edit.

**Exit:** supported property changes survive save/reopen in LE/BE and affect only
intended bytes/dependencies. Undo to source state restores byte-exact output.
Unsupported edits are identified. P4 alone does not complete NV2 authoring.

### P5 — NV2 geometry/topology authoring and dependent-data compiler

**Depends on:** P0–P2 and P4. Largest remaining work and highest uncertainty.

1. Define finite navigable cells and portals from the verified BSP model. Support
   create/duplicate/delete cells/groups, supported boundary/plane manipulation,
   portal position/extent editing and connect/disconnect operations. Arbitrary
   triangle painting is not an assumed format capability. Unsupported shape
   changes remain disabled until the compiler can represent them.
2. Implement a deterministic compiler: regenerate BSP planes/branches/leaves,
   block indices, cell IDs and portals. Preserve IDs where possible and return
   explicit remaps for structural changes. Validate shared boundaries, winding,
   positive extents, compatible floors and cross-group links.
3. Apply remaps to exports and RNOD/RREF/RIDX. Regenerate DTBL/RFLG using verified
   metrics, flags, triangular/partial-table rules and sentinels. Verify generated
   tables with independent routing calculations.
4. Rebuild affected SBLK/SAFT data or prove independence for each supported edit.
   If dependencies remain unknown, keep affected geometry saves blocked and P5
   incomplete. Parsing successfully does not justify retaining stale safety or
   acceleration data.
5. Implement offline position-to-cell and segment/portal queries using verified
   runtime rules. Compare compiled/reopened data with independent containment/
   adjacency checks: stacked floors, boundary tolerance, unreachable regions and
   disabled passages.
6. Integrate geometry handles/topology commands into history as atomic edits.
   Recompile on committed edits or an explicit build action, with cancellation
   and diagnostics; avoid full recompilation on every mouse movement.

**Exit:** a small authored multi-cell/group fixture and a controlled real-stage
edit compile, save, reopen and route correctly. All dependent indices/tables are
current. Geometry and connectivity editing are demonstrated; property-only
editing does not satisfy this milestone.

### P6 — Cross-resource diagnostics and release validation

**Depends on:** P3/P5 for completion; diagnostics can be added earlier.

1. Overlay GEOM routes/spawns with ZON/NV2. Report actual cell membership,
   height/layer, connectivity and collision intersections where supported.
   Distinguish nearest-node distance from membership or traversability.
2. Resolve known navigation hashes and GEOM route names from GCX where the
   existing parser permits. The handoff identifies `962FBC` as navigation-object
   registration and `18227C` as passage flags `0x42`; `5F08DC` is AimTarget.
   Do not resurrect the obsolete obstacle-controller interpretation.
3. Separate static findings from runtime state: perception targets, reservations,
   accepted nodes, dynamic blocker changes and frame-rate timer defects are not
   inferred from a successful asset validation.
4. Exercise the GUI and export test assets to a separate staging folder. Use a
   controlled game test with documented executable/plugin versions and baseline
   assets. Compare patrol, pursuit, stacked floors and blocked passages. Record
   observed results and remaining failures separately for ZON and NV2.
5. Document supported versions/operations, opaque chunks and runtime prerequisites.
   N004A's PC RNOD swap-cache repair belongs to runtime integration; Haven's
   serializer does not repair that loader defect.

**Exit:** viewing, authoring, undo/redo and save/reopen acceptance passes for both
formats, with recorded runtime confirmation of supported exported changes.
Automated asset tests alone do not establish working enemy navigation.

## 5. Validation matrix

| Area | Required evidence |
| --- | --- |
| Parsing | Independent LE/BE fixtures; truncation/overflow, invalid indices, nonfinite values, empty groups, unknown chunks/versions |
| ZON | Utility volumes, sparse/duplicate IDs, link capacity, disconnected/asymmetric distances, overflow, all-pairs rebuild and native progress replay |
| NV2 | Verified geometry/BSP leaf selection, boundary tolerance, cross-group references, partial tables, mixed-endian SAFT |
| Writers | Exact no-op saves, edited semantic round trips, deterministic rebuilds, unknown-bit/padding preservation, relocation and unsupported-chunk guards |
| Editing | Drag coalescing/cancel, structural remaps, undo/redo, saved checkpoints, selection stability, rejected edits leaving state intact |
| Workspace | Physical/QAR/DAR saves, companion retention, ambiguous discovery, load races, save failure/external changes, unrelated archive entries unchanged |
| Rendering | Picking after rebuild, selected-only focus, invalid/empty bounds, floor filtering, transparency/winding and GEOM alignment |
| Performance | N004A parse/build/save/query times, allocations/batches, responsive viewport, cached toggles and cancellation; no full NV2 rebuild on ZON selection |
| Runtime | Fingerprinted before/after exports and observed traversal through edited regions; distinguish unresolved AI/runtime behavior |

Implementation checks:

```bash
dotnet build HavenStudio.sln --no-restore
dotnet test HavenStudio.Tests/HavenStudio.Tests.csproj --no-restore --filter 'Category!=Corpus'
dotnet test HavenStudio.Tests/HavenStudio.Tests.csproj --no-restore --filter 'FullyQualifiedName~Navigation&Category=Corpus'
```

Restore dependencies first when needed. `global.json` requests SDK 10 with
roll-forward enabled. Run focused checks per milestone and the full non-corpus
suite for integration. Navigation corpus tests now fail explicitly when their
required fixtures are missing; configure the environment paths below.

Original planning baseline (superseded by implementation results above):

- Focused non-corpus navigation tests: **10 passed**, including project compilation
  by `dotnet test`. NV2 view tests still assert the speculative interpretation.
- N004A conversion and the two-file vanilla conversion test: **2 passed**. All
  four files below were present. This proves conversion preservation, not NV2
  geometry correctness or runtime behavior.
- Full solution/full corpus, GUI and gameplay checks were not run in this pass.

## 6. References and reproducible fixtures

Primary references:

- [Enemy navigation handoff](../../MGS4-Debug/ENEMY_NAVIGATION_HANDOFF.md): newest
  corrections take precedence; older deployments/next-session advice are historical.
- [Navigation tools](../../MGS4-Debug/tools/n004a-navigation/README.md) and
  [full graph audit](../../MGS4-Debug/tools/n004a-navigation/FULL_GRAPH_AUDIT.md).
  Adapt reusable graph work into Haven; do not depend on ephemeral `/tmp` tools.
- PC pseudocode: `/mnt/0E88FF7D88FF619F/RE/mgs4/mgs4_dump.exe.c`.
- DWARF source: `/home/trigger/Desktop/stuff/dwarf_to_c-master/src/srctree/source/system/libnv2/`.
  Many bodies are empty reconstructions; older types do not prove PC disk layouts.

Local sample roots used by `NavigationFormatTests`:

- Arcade: `/mnt/0E88FF7D88FF619F/Games/MGA_2011092900/cdrom.img/stage/n004a`.
- Vanilla: `/mnt/0E88FF7D88FF619F/Games/Backups/BLUS30109-[METAL GEAR SOLID 4GUNS OF THE PATRIOTS]_dat/PS3_GAME/USRDIR/mgs`;
  files `stage/s04a10l/s04a10l.zon` and `slotdat/slot_s04a20l/2/c88316.nv2`.
- Overrides: `HAVENSTUDIO_ARCADE_NAVIGATION_DIRECTORY`,
  `HAVENSTUDIO_VANILLA_ZON_PATH`, `HAVENSTUDIO_VANILLA_NV2_PATH`,
  `HAVENSTUDIO_VANILLA_MGS_ROOT`.

Fingerprints measured during this pass:

| Source | Bytes | SHA-256 |
| --- | ---: | --- |
| Arcade `n004a.zon` | 254,908 | `8eee7710b6894fabc2e1455334d427998682d8c3bd365fea0dbf272b7378d400` |
| Arcade `n004a.nv2` | 3,685,696 | `fae6f1040c1c1343057c943cb7b0c52fc1f31d9087b77b48d785a5cf2dd62c85` |
| Vanilla `s04a10l.zon` | 96,624 | `2ab3d3b74477998407605d106d04278d58b9debfedf7af4d789693f52e8d7183` |
| Vanilla `c88316.nv2` | 208,640 | `df4f9db670a4bb1acd87159cf36dd43a9087c865d21ed5126cb8c3fe1b4b6902` |

The corrected deployed graph at the top of the handoff has 198 nodes, 648 directed
links and 19,503 costs; the original graph has 650 links. Alternate `9C8608` has
212 nodes and 714 links. Fingerprint original, converted and edited candidates
separately; do not apply one variant's expected counts to another.

## 7. Delivery order and completion checklist

Start P0 for the format contract; P1 and ZON work can make independent progress.
Then complete P2, P3, P4, P5 and P6. Split milestones into reviewable parser/service/
UI changes with exit evidence. Estimate the NV2 compiler after P0 resolves its
dependencies; do not disguise that uncertainty as a small rendering task.

- [x] Verified NV2 BSP/cell/link views replace the triangle assumption; full authoring schema remains open.
- [x] ZON/NV2 load together and survive workspace lifecycle changes.
- [ ] ZON volumes/graphs and NV2 cells/portals align with map geometry and floors.
- [ ] ZON property/topology edits, cost rebuilds and real serialization work.
- [ ] NV2 property edits and lossless serialization work.
- [ ] NV2 geometry/topology edits rebuild affected indices/tables/safety data.
- [x] Undo/redo, dirty checkpoints, Save/Save As and archive persistence work for supported operations.
- [ ] Full-plan independent fixtures, local corpus and GUI acceptance pass (supported-subset checks pass).
- [ ] Controlled exports pass recorded runtime validation.

Automatic navigation generation from arbitrary collision meshes, runtime AI
repairs, and automatic GCX scenario rewrites are separate projects. They are not
prerequisites for the manual navigation authoring workflow defined here.
