using System.Globalization;
using HavenStudio.Extensions;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;
using HavenStudio.Navigation;

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("usage: navgen <file.geom> [options]");
    Console.WriteLine();
    Console.WriteLine("Generates a ZON movement graph and NV2 spatial container for enemy pathfinding");
    Console.WriteLine("from the collision triangles flagged in a GEOM file.");
    Console.WriteLine();
    Console.WriteLine("options:");
    Console.WriteLine("  --outdir <dir>          Output directory (default: the GEOM directory)");
    Console.WriteLine("  --zon <name>            ZON file name (default: <stem>.zon)");
    Console.WriteLine("  --nv2 <name>            NV2 file name (default: <stem>.nv2)");
    Console.WriteLine("  --endian <big|little>   GEOM input and output endianness (default: big)");
    Console.WriteLine("  --no-write              Report only; do not write output files");
    Console.WriteLine();
    Console.WriteLine("grid build (game units, 1000 per metre):");
    Console.WriteLine("  --step <n>              Grid cell edge (default 250)");
    Console.WriteLine("  --stride <n>            Grid cells between candidate nodes (default 4)");
    Console.WriteLine("  --clearance <n>         Clearance radius eroded from hazards (default 2000)");
    Console.WriteLine("  --maxlinks <n>          Links per node cap (default 12)");
    Console.WriteLine("  --min-nodes <n>         (default 2)   --max-nodes <n> (default 256)");
    Console.WriteLine("  --floor-y-min <f>       Floor height band, low (default -1000)");
    Console.WriteLine("  --floor-y-max <f>       Floor height band, high (default 1000)");
    Console.WriteLine("  --obstacle-y-min <f>    Obstacle band, low (default -700)");
    Console.WriteLine("  --obstacle-y-max <f>    Obstacle band, high (default 7000)");
    Console.WriteLine("  --floor-step <f>        Walkable step above floor (default 300)");
    Console.WriteLine("  --floor-ceiling <f>     Walkable ceiling above floor (default 6000)");
    Console.WriteLine("  --max-floor-delta <f>   Neighbour floor delta limit (default 300)");
    Console.WriteLine("  --ref-zon <path>        Derive the floor Y band from an existing ZON's node heights");
    Console.WriteLine("  --seed <z>,<x>          Seed cell; default is the largest clearance component");
    Console.WriteLine();
    Console.WriteLine("emitted file layout:");
    Console.WriteLine("  --portal-half-width <f> (default 500)   --portal-height <f> (default 1500)");
    Console.WriteLine("  --zon-node-size <x>,<y>,<z>  (default 500,500,500)");
    Console.WriteLine("  --zone-hash <hex>       (default 0x4E3447)");
    Console.WriteLine("  --node-hash-base <hex>  (default 0x470000)");
    return 0;
}

var opt = new Options();
if (!opt.Parse(args)) return 1;
if (!File.Exists(opt.GeomPath))
{
    Console.Error.WriteLine($"error: {opt.GeomPath} does not exist.");
    return 1;
}

try
{
    NavBuildOptions? buildOptions = opt.BuildSpecified ? opt.Build : null;
    if (!string.IsNullOrEmpty(opt.RefZonPath))
    {
        if (!File.Exists(opt.RefZonPath))
        {
            Console.Error.WriteLine($"error: {opt.RefZonPath} does not exist.");
            return 1;
        }
        var reference = ZonFile.Read(new MemoryStream(File.ReadAllBytes(opt.RefZonPath), writable: false));
        NavBuildOptions referenceBand = NavigationGenerator.FromReferenceZon(reference);
        buildOptions = (buildOptions ?? new NavBuildOptions()) with
        {
            FloorYMin = referenceBand.FloorYMin,
            FloorYMax = referenceBand.FloorYMax
        };
    }
    var result = NavigationGenerator.GenerateFromBytes(
        File.ReadAllBytes(opt.GeomPath),
        opt.Endianness,
        buildOptions,
        opt.Zon,
        opt.Nv2);

    PrintSummary(opt, result);
    if (opt.NoWrite) return 0;

    var outDir = string.IsNullOrEmpty(opt.OutDir)
        ? Path.GetDirectoryName(Path.GetFullPath(opt.GeomPath))!
        : Path.GetFullPath(opt.OutDir);
    Directory.CreateDirectory(outDir);
    var stem = Path.GetFileNameWithoutExtension(opt.GeomPath);
    string zonName = string.IsNullOrEmpty(opt.ZonName) ? $"{stem}.zon" : opt.ZonName;
    string nv2Name = string.IsNullOrEmpty(opt.Nv2Name) ? $"{stem}.nv2" : opt.Nv2Name;
    File.WriteAllBytes(Path.Combine(outDir, zonName), result.Zon);
    File.WriteAllBytes(Path.Combine(outDir, nv2Name), result.Nv2);
    Console.WriteLine($"wrote {Path.Combine(outDir, zonName)} ({result.Zon.Length} bytes)");
    Console.WriteLine($"wrote {Path.Combine(outDir, nv2Name)} ({result.Nv2.Length} bytes)");
    return 0;
}
catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or OverflowException or IndexOutOfRangeException or InvalidOperationException)
{
    Console.Error.WriteLine($"error: {e.Message}");
    if (opt.Trace)
    {
        Console.Error.WriteLine(e.StackTrace);
    }
    return 1;
}

static void PrintSummary(Options opt, NavigationOutput result)
{
    var graph = result.Graph;
    var culture = CultureInfo.InvariantCulture;
    Console.WriteLine($"=== {Path.GetFileName(opt.GeomPath)} (endianness={opt.Endianness})");
    Console.WriteLine($"nodes={graph.Nodes.Length} links={graph.Edges.Length} pairCosts={graph.PairCosts.Length}");
    int stride = result.Options.NodeStride;
    int requestedStride = opt.BuildSpecified ? opt.Build.NodeStride : 4;
    Console.WriteLine($"stride={stride}{(stride != requestedStride ? $" (auto-coarsened from {requestedStride} to fit the node cap)" : "")} routeLinks={graph.LinkCandidates.Length}");
    Console.WriteLine($"cost range=[{graph.MinPairCost},{graph.MaxPairCost}]");
    string F(float v) => v.ToString("0.##", culture);
    Console.WriteLine(
        $"pos x=[{F(graph.Nodes.Min(n => n.X))},{F(graph.Nodes.Max(n => n.X))}] " +
        $"y=[{F(graph.Nodes.Min(n => n.Y))},{F(graph.Nodes.Max(n => n.Y))}] " +
        $"z=[{F(graph.Nodes.Min(n => n.Z))},{F(graph.Nodes.Max(n => n.Z))}]");
    int maxLinks = 0;
    for (int node = 0; node < graph.Nodes.Length; node++)
    {
        int links = 0;
        foreach (var edge in graph.Edges) links += edge.A == node || edge.B == node ? 1 : 0;
        if (links > maxLinks) maxLinks = links;
    }
    Console.WriteLine($"maxLinks/node={maxLinks}");
}

sealed class Options
{
    public string GeomPath { get; private set; } = "";
    public string OutDir { get; set; } = "";
    public string ZonName { get; set; } = "";
public string Nv2Name { get; set; } = "";
public string RefZonPath { get; private set; } = "";
public bool NoWrite { get; set; }
    public bool Trace { get; set; }
    public Endianness Endianness { get; set; } = Endianness.Big;

    public NavBuildOptions? Build { get; set; }
    public bool BuildSpecified { get; private set; }

    private void SetBuild(Func<NavBuildOptions, NavBuildOptions> modify)
    {
        Build = modify(Build ?? new NavBuildOptions());
        BuildSpecified = true;
    }
    public ZonGenerateOptions Zon { get; set; } = new();
    public Nv2GenerateOptions Nv2 { get; set; } = new();

    public bool Parse(string[] args)
    {
        int i = 0;
        for (; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--outdir": OutDir = Next("outdir"); break;
                case "--zon": ZonName = Next("zon"); break;
case "--nv2": Nv2Name = Next("nv2"); break;
case "--ref-zon": RefZonPath = Next("ref-zon"); break;
                case "--endian":
                    switch (Next("endian").ToLowerInvariant())
                    {
                        case "big": Endianness = Endianness.Big; break;
                        case "little": Endianness = Endianness.Little; break;
                        default: return Fail("endian must be 'big' or 'little'.");
                    }
                    break;
                case "--no-write": NoWrite = true; break;
                case "--trace": Trace = true; break;
                case "--step": SetBuild(b => b with { Step = Int("step") }); break;
                case "--stride": SetBuild(b => b with { NodeStride = Int("stride") }); break;
                case "--clearance": SetBuild(b => b with { ClearanceRadius = Float("clearance") }); break;
                case "--maxlinks": SetBuild(b => b with { MaxLinks = Int("maxlinks") }); break;
                case "--min-nodes": SetBuild(b => b with { MinNodes = Int("min-nodes") }); break;
                case "--max-nodes": SetBuild(b => b with { MaxNodes = Int("max-nodes") }); break;
                case "--floor-y-min": SetBuild(b => b with { FloorYMin = Float("floor-y-min") }); break;
                case "--floor-y-max": SetBuild(b => b with { FloorYMax = Float("floor-y-max") }); break;
                case "--obstacle-y-min": SetBuild(b => b with { ObstacleYMin = Float("obstacle-y-min") }); break;
                case "--obstacle-y-max": SetBuild(b => b with { ObstacleYMax = Float("obstacle-y-max") }); break;
                case "--floor-step": SetBuild(b => b with { FloorStepLimit = Float("floor-step") }); break;
                case "--floor-ceiling": SetBuild(b => b with { FloorStepCeiling = Float("floor-ceiling") }); break;
                case "--max-floor-delta": SetBuild(b => b with { MaxFloorDelta = Float("max-floor-delta") }); break;
                case "--seed":
                    var parts = Next("seed").Split(',');
                    if (parts.Length != 2 ||
                        !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seedZ) ||
                        !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seedX))
                    {
                        return Fail("seed must be '<z>,<x>' grid cells.");
                    }
        SetBuild(b => b with { SeedCell = (seedZ, seedX) });
                    break;
                case "--portal-half-width": Nv2 = Nv2 with { PortalHalfWidth = Float("portal-half-width") }; break;
                case "--portal-height": Nv2 = Nv2 with { PortalHeight = Float("portal-height") }; break;
                case "--zon-node-size":
                    var size = Next("zon-node-size").Split(',');
                    if (size.Length != 3 || !size.All(p => float.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
                    {
                        return Fail("zon-node-size must be '<x>,<y>,<z>'.");
                    }
                    Zon = Zon with
                    {
                        NodeSize = (
                            float.Parse(size[0], NumberStyles.Float, CultureInfo.InvariantCulture),
                            float.Parse(size[1], NumberStyles.Float, CultureInfo.InvariantCulture),
                            float.Parse(size[2], NumberStyles.Float, CultureInfo.InvariantCulture))
                    };
                    break;
                case "--zone-hash": Zon = Zon with { ZoneHash = Hex("zone-hash") }; break;
                case "--node-hash-base": Zon = Zon with { NodeHashBase = Hex("node-hash-base") }; break;
                default:
                    if (arg.StartsWith('-')) return Fail($"unknown option {arg}.");
                    if (!string.IsNullOrEmpty(GeomPath)) return Fail("only one GEOM file is accepted.");
                    GeomPath = arg;
                    break;
            }
        }

        return !string.IsNullOrEmpty(GeomPath);

        string Next(string name)
        {
            if (i + 1 >= args.Length)
            {
                throw new InvalidDataException($"{name} requires a value.");
            }
            return args[++i];
        }

        int Int(string name)
        {
            string value = Next(name);
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                throw new InvalidDataException($"{name} must be an integer, got {value}.");
            }
            return parsed;
        }

        float Float(string name)
        {
            string value = Next(name);
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
            {
                throw new InvalidDataException($"{name} must be a number, got {value}.");
            }
            return parsed;
        }

        int Hex(string name)
        {
            string value = Next(name);
            string digits = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? value.Substring(2)
                : value;
            if (!int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int parsed))
            {
                throw new InvalidDataException($"{name} must be a hex integer, got {value}.");
            }
            return parsed;
        }

        bool Fail(string message)
        {
            Console.Error.WriteLine($"error: {message}");
            return false;
        }
    }
}
