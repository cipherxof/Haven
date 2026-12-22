# GEOM collision references

How collision meshes for placed objects are stored, and how a model finds its mesh. Measured on 2026-12-21 on the 22
GEOM files of Metal Gear Arcade (little-endian). MGS4 and MGO2 files were not checked. **A copied mesh has never been
tried in the running game.**

Code: `Formats/Geo/GeomFile.References.cs`, `Services/Game/GameMesh.cs`, `Services/Game/CollisionMeshName.cs`.

## Where it is used

A script places a model with `-model` and names its collision mesh:

| Command | Parameter |
| --- | --- |
| `NewPutObject` and most others | `-ref` (hash `849B36`) |
| Cars, `chara [07E1F9]` | `-bullet_collision` (hash `30BDB7`) |
| `NewTestTree_02` | `-collision` (hash `31C62D`) |

The value is the hash of a reference in the GEOM of the stage.

## Layout of the chunk

1. The list of references, `0x70` bytes each (`GeoPrimRef`), with hash, matrix and the offset of its blocks.
2. A table of absolute offsets with 28, 56 or 112 values. Only the first two slots are used, no matter whether the
   file has 5 or 99 references. They point to the blocks in part 5. **What the game does with them is unknown.**
3. The blocks of all meshes, `0x20` bytes each. One material header follows the last block of each mesh.
4. The faces and vertices of the blocks.
5. The blocks that the table points to.

| Block flag | Meaning |
| --- | --- |
| `0x10` | More blocks of the same mesh follow. It has no material header of its own |
| `0x11` | Last block of a mesh, the material header follows |
| `0x13` | Last block of the last mesh |

- `MaterialOffset` of a block is 0 or points to the material header of its mesh.
- `GEO_REF` primitives in the stage's own collision hold the absolute offset of a mesh's blocks. `n002a`, `n012a`,
  `n014a` and `n018a` have them. Everything that changes the size of what comes before has to correct them.

A new mesh therefore needs a list entry, its blocks with one header, its data, the end mark on the right block, and
corrected offsets. It needs no entry in the table. `AddReferenceMesh` inserts it before the last mesh.

**Checked in memory:** each of the 328 different meshes was added to each of the 21 readable GEOMs, saved and read
back. The copies equal their source, everything else is unchanged, and removing them restores the file byte for byte.

**Exceptions**

- `n021a` does not come back byte for byte even without a change (32 bytes shorter). Not investigated.
- `n023a` cannot be read as a whole: a vertex header has a length beyond the end of the file. Its meshes can be read
  one by one.
- Two meshes have damaged material headers and cannot be copied: `B74615` in `n020a` and `FA5653` in `n021a`.

## Finding the mesh of a model

1. **By script.** The mesh that scripts use most for this model, if any GEOM of the game has it (69 models).
2. **By name**, when no script places it. Accepted only if one stage has both the model and the mesh. 86 models fit.

Together 97 of the 1,244 Arcade models have a mesh. Script and name disagree a few times, for example for
`s03a_car04_sk`; the script wins.

Names are hashed with `Utils.String.HashString`. A mesh has the model's name behind a prefix whose text is unknown.
Its hash is `22C5DF`, so hashing can continue from there. Three forms occur: the same name, the name without `_sk`,
and `_sk` replaced by an unknown ending of 10 characters.

Only loose `.geom` and `.gcx` files are searched. In the Arcade game all of them are loose. Files inside archives, as
other games may have them, are not found.
