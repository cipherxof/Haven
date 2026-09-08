# Navigation validation tools

These tools inspect locally supplied assets. No game asset is included here.
See [implementation status](../../docs/navigation-implementation.md) and the
[verified NV2 subset](../../docs/formats/nv2.md).

## Automated checks

From the repository root, with .NET SDK 10 and restored dependencies:

```bash
dotnet build HavenStudio.sln --no-restore
dotnet test HavenStudio.Tests/HavenStudio.Tests.csproj --no-build --filter 'Category!=Corpus'
dotnet test HavenStudio.Tests/HavenStudio.Tests.csproj --no-build --filter 'FullyQualifiedName~Navigation&Category=Corpus'
```

Navigation corpus tests fail explicitly for missing required fixtures. Configure
these overrides when the defaults in `NavigationFormatTests` do not match your
machine:

- `HAVENSTUDIO_ARCADE_NAVIGATION_DIRECTORY`: directory containing original
  `n004a.zon` and `n004a.nv2`.
- `HAVENSTUDIO_VANILLA_ZON_PATH`: vanilla `s04a10l.zon`.
- `HAVENSTUDIO_VANILLA_NV2_PATH`: vanilla `c88316.nv2`.
- `HAVENSTUDIO_VANILLA_MGS_ROOT`: unpacked vanilla `USRDIR/mgs` corpus root.

The N004A edit test copies its ZON to a temporary directory, removes 90↔84 from
zone hash `88DF78`, and checks every rebuilt cost independently. It never saves
the original. Supply the fingerprinted original, not a previously edited variant.

## Independent NV2 inspection

The Python utility uses direct `struct` decoding, independently of the C# parser:

```bash
python3 tools/navigation/inspect_nv2.py /path/n004a.nv2 /path/c88316.nv2 --output /tmp/navigation-corpus.json
```

It records fingerprints, cell/plane/link counts, flags and portal bounds. The
checked-in [manifest](../../docs/formats/navigation-corpus.json) includes the
Arcade, vanilla BSP and empty vanilla stage-root samples. It is an inspection
tool for that schema, not a complete NV2 validator or compiler.

## Live GUI capture

The optional capture project launches the real Haven window, loads a stage,
checks numeric editing/history and actual viewport drag methods when ZON is
present, then captures overview and selected-portal images. It requires a working
Linux X11/OpenGL desktop and ImageMagick's `import` command. A portal-only stage
skips ZON editing. Use **Little** for Arcade and **Big** for vanilla PS3 assets.

```bash
dotnet run --project tools/navigation/capture/NavigationCapture.csproj -- /path/stage/n004a Little /tmp/haven-navigation-capture
dotnet run --project tools/navigation/capture/NavigationCapture.csproj -- /path/slotdat/slot_s04a20l/2 Big /tmp/haven-navigation-vanilla
```

Edits are in memory and undone; shutdown discards the temporary session. No game
asset is saved. Only the output directory receives PNGs and `capture.log`.
Failures return a nonzero exit code. The captures are visual acceptance evidence;
the harness does not launch the game or validate enemy traversal.
