using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Gcx;
using HavenStudio.Formats.Geo;
using HavenStudio.Utils;

namespace HavenStudio.Editors.GcxEditing;

/// <summary>A game mode, with the number that the game and the scripts of its stages have for it.</summary>
public enum GameMode
{
    Deathmatch = 0,
    TeamDeathmatch = 1,
    RescueMission = 2,
    CaptureMission = 3,
    SneakingMission = 4,
    BaseMission = 5,
    BombMission = 6,
    TeamSneaking = 7,
    StealthDeathmatch = 12,
    Interval = 13,
    SoloCapture = 15,
    RaceMission = 16
}

/// <summary>The sides of a mode. The scripts call the first two "off" and "def".</summary>
public enum SpawnSide
{
    A,
    B,
    Snake
}

/// <summary>The markers that the script names for one side of a mode, as places to start.</summary>
/// <param name="IsRespawn">Whether players come back there. They start the round at the others.</param>
/// <param name="Markers">The names, which the stage does not have to have.</param>
public sealed record ModeSpawns(
    GameMode Mode, bool IsSmallRoom, SpawnSide Side, bool IsRespawn, IReadOnlyList<uint> Markers);

/// <summary>A marker that only some modes have, such as a base, a target or an item.</summary>
/// <param name="Spawns">The markers of a base where players can come back.</param>
public sealed record ModeObjective(GameMode Mode, bool IsSmallRoom, uint Marker, IReadOnlyList<uint> Spawns);

/// <summary>
/// The markers that a stage uses in each game mode. Its script asks the game for the mode, and names the markers of the
/// spawns, bases, targets and items under these conditions. Small rooms have markers of their own.
/// </summary>
public sealed class StageModes
{
    private const uint RuleCommand = 0xF576C7; // COM_svGetRule
    private const uint SmallRoomCommand = 0x47E592; // ComHostingSmallRoom
    private const uint SpawnsCommand = 0x4EF1F0; // ComNetPlayerSetArgs

    /// <summary>The scripts also ask for modes without a name here, such as the training. This is the last one.</summary>
    private const int LastRule = 20;
    private const uint LargestName = 0xFFFFFF;

    /// <summary>
    /// Where Snake spawns. The scripts name these markers in every mode, but only Sneaking Mission has a team for him.
    /// </summary>
    private static readonly HashSet<uint> SnakeOptions = [GclNames.Hash("sne_init"), GclNames.Hash("sna_resx")];

    private static readonly (uint Option, SpawnSide Side, bool IsRespawn)[] SpawnOptions =
    [
        (GclNames.Hash("off_init"), SpawnSide.A, false),
        (GclNames.Hash("off_resp"), SpawnSide.A, true),
        (GclNames.Hash("def_init"), SpawnSide.B, false),
        (GclNames.Hash("def_resp"), SpawnSide.B, true),
        (GclNames.Hash("sne_init"), SpawnSide.Snake, false),
        (GclNames.Hash("sna_resx"), SpawnSide.Snake, true)
    ];

    /// <summary>The targets of small rooms and of others are options of the same command.</summary>
    private static readonly HashSet<uint> SmallRoomOptions = [GclNames.Hash("propM")];
    private static readonly HashSet<uint> LargeRoomOptions = [GclNames.Hash("prop0"), GclNames.Hash("prop1")];

    /// <summary>The options with one marker. Those with a group of markers are left out.</summary>
    private static readonly uint[] ObjectiveOptions =
        [.. new[] { "prop", "prp", "propM", "prop0", "prop1", "propA", "propB" }.Select(name => GclNames.Hash(name))];

    /// <summary>The places around a base where players can come back.</summary>
    private static readonly uint[] BaseSpawnOptions =
        [.. new[] { "resp1", "resp2", "resp3", "resp4" }.Select(name => GclNames.Hash(name))];

    /// <summary>The goals, which the game knows by name without the script.</summary>
    private static readonly Dictionary<(GameMode, bool IsSmallRoom), uint[]> Goals = new()
    {
        [(GameMode.RescueMission, false)] = [GclNames.Hash("PRP_RES_GOAL_01")],
        [(GameMode.RescueMission, true)] = [GclNames.Hash("PRP_RES_GOAL_00")],
        [(GameMode.CaptureMission, false)] = [GclNames.Hash("PRP_RUGBY_GOAL_A1"), GclNames.Hash("PRP_RUGBY_GOAL_B1")],
        [(GameMode.CaptureMission, true)] = [GclNames.Hash("PRP_RUGBY_GOAL_A0"), GclNames.Hash("PRP_RUGBY_GOAL_B0")],
        [(GameMode.TeamSneaking, false)] = [GclNames.Hash("PRP_TEAM_SNEAKING_GOAL_01")],
        [(GameMode.TeamSneaking, true)] = [GclNames.Hash("PRP_MINI_TEAM_SNEAKING_GOAL_01")]
    };

    private readonly Dictionary<(GameMode Mode, bool IsSmallRoom), HashSet<uint>> _used;
    private readonly Dictionary<(GameMode Mode, bool IsSmallRoom), EffectModels> _models;
    private readonly Dictionary<bool, RaceCourse> _raceCourses;
    private readonly HashSet<uint> _always;
    private readonly HashSet<uint> _sometimes;
    private readonly HashSet<uint> _byRoomSize = [];

    private StageModes(
        Dictionary<(GameMode Mode, bool IsSmallRoom), HashSet<uint>> used,
        Dictionary<(GameMode Mode, bool IsSmallRoom), EffectModels> models,
        Dictionary<bool, RaceCourse> raceCourses,
        IReadOnlyList<ModeSpawns> spawns,
        IReadOnlyList<ModeObjective> objectives)
    {
        Spawns = spawns;
        _used = used;
        _models = models;
        _raceCourses = raceCourses;
        _sometimes = used.Values.SelectMany(names => names).ToHashSet();
        _always = _sometimes.Where(name => used.Values.All(names => names.Contains(name))).ToHashSet();
        _sometimes.ExceptWith(_always);
        Objectives = objectives.Where(objective => !_always.Contains(objective.Marker)).ToArray();
        foreach (var (key, names) in used.Where(pair => pair.Key.IsSmallRoom))
        {
            _byRoomSize.UnionWith(names.Except(used[key with { IsSmallRoom = false }]));
            _byRoomSize.UnionWith(used[key with { IsSmallRoom = false }].Except(names));
        }
    }

    /// <summary>
    /// Where players start. A mode that the script sets no spawns for is left out, and so are spawns that are only known
    /// while the script runs. A side of a mode that the script forgets has an empty list.
    /// </summary>
    public IReadOnlyList<ModeSpawns> Spawns { get; }

    /// <summary>The bases, targets, goals and items of the modes. Those that every mode has are left out.</summary>
    public IReadOnlyList<ModeObjective> Objectives { get; }

    /// <summary>The goals of a mode, which the game looks for by name.</summary>
    public static IReadOnlyList<uint> GetGoals(GameMode mode, bool isSmallRoom) =>
        Goals.GetValueOrDefault((mode, isSmallRoom)) ?? [];

    /// <summary>Whether the script asks for the mode at all.</summary>
    public static bool IsAskedFor(StageScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        return script.Commands.Any(command => command.Kind == RuleCommand);
    }

    /// <summary>Follows the script once for every mode, which takes a moment.</summary>
    public static StageModes Read(Gcx document, GclNames names, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        var used = new Dictionary<(GameMode, bool), HashSet<uint>>();
        var models = new Dictionary<(GameMode, bool), EffectModels>();
        var raceCourses = new Dictionary<bool, RaceCourse>();
        var spawns = new List<ModeSpawns>();
        var objectives = new List<ModeObjective>();
        for (var rule = 0; rule <= LastRule; rule++)
        {
            foreach (var isSmallRoom in new[] { false, true })
            {
                var mode = (GameMode)rule;
                var answers = new Dictionary<uint, long>
                {
                    [RuleCommand] = rule,
                    [SmallRoomCommand] = isSmallRoom ? 1 : 0
                };
                var commands = ScriptWalker.Walk(document, names, cancellationToken, answers);
                models[(mode, isSmallRoom)] = EffectModels.Find(commands);
                if (mode == GameMode.RaceMission)
                {
                    raceCourses[isSmallRoom] = RaceCourse.Find(commands);
                }
                used[(mode, isSmallRoom)] = commands
                    .Where(command => command.IsCalled)
                    .SelectMany(command => FindNames(command, document, mode, isSmallRoom))
                    .Concat(GetGoals(mode, isSmallRoom))
                    .ToHashSet();
                if (Enum.IsDefined(mode))
                {
                    spawns.AddRange(FindSpawns(commands, document, mode, isSmallRoom));
                    objectives.AddRange(FindObjectives(commands, document, mode, isSmallRoom));
                }
            }
        }
        return new StageModes(used, models, raceCourses, spawns, objectives);
    }

    /// <summary>What the game shows at the markers in one mode.</summary>
    public EffectModels GetModels(GameMode mode, bool isSmallRoom) => _models[(mode, isSmallRoom)];

    public RaceCourse GetRaceCourse(bool isSmallRoom) => _raceCourses[isSmallRoom];

    /// <summary>What the full map of the game shows at the start of a mode.</summary>
    /// <param name="placed">The markers of the stage. The others get no sign and no number.</param>
    public IReadOnlyList<MapObjective> FindMapObjectives(IReadOnlySet<uint> placed, GameMode mode, bool isSmallRoom)
    {
        ArgumentNullException.ThrowIfNull(placed);
        var models = GetModels(mode, isSmallRoom);
        var signs = MarkersOf(isSmallRoom)
            .Where(placed.Contains)
            .Select(marker => (Marker: marker, Sign: MapSigns.Find(models[marker])))
            .ToArray();
        var others = signs
            .Where(sign => sign.Sign is not (null or MapSign.Base))
            .Select(sign => new MapObjective(sign.Marker, sign.Sign!.Value));
        if (mode == GameMode.RaceMission)
        {
            // The teams start at the first two checkpoints, so their terminals are there.
            return
            [
                .. GetRaceCourse(isSmallRoom).Checkpoints.Where(placed.Contains).Select((marker, number) => number switch
                {
                    0 => new MapObjective(marker, MapSign.RedTerminal),
                    1 => new MapObjective(marker, MapSign.BlueTerminal),
                    _ => new MapObjective(marker, MapSign.Base, number)
                }),
                .. others
            ];
        }

        var bases = signs.Where(sign => sign.Sign == MapSign.Base).Select(sign => sign.Marker).ToArray();
        if (isSmallRoom)
        {
            // The script has other bases for ten players and more. A small room never has that many.
            var large = MarkersOf(false).ToHashSet();
            bases = bases.All(large.Contains) ? bases : [.. bases.Where(marker => !large.Contains(marker))];
        }
        return [.. others, .. bases.Select((marker, index) => new MapObjective(marker, MapSign.Base, index + 1))];

        IEnumerable<uint> MarkersOf(bool ofSmallRoom) => Objectives
            .Where(objective => objective.Mode == mode && objective.IsSmallRoom == ofSmallRoom)
            .Select(objective => objective.Marker);
    }

    /// <summary>The markers to leave out to see those of one mode, with the folders that hold nothing else.</summary>
    /// <param name="withShared">Keeps the markers that are the same in every mode, such as those of sounds and smoke.</param>
    public IReadOnlySet<GeoEffect> FindOthers(
        IReadOnlyList<GeoEffect> markers,
        GameMode mode,
        bool isSmallRoom,
        bool withShared)
    {
        ArgumentNullException.ThrowIfNull(markers);
        var used = _used[(mode, isSmallRoom)];
        var others = new HashSet<GeoEffect>(ReferenceEqualityComparer.Instance);
        foreach (var marker in markers)
        {
            Visit(marker, withShared);
        }
        return others;

        // A marker that the script does not name is as good as the folder it is in.
        bool Visit(GeoEffect marker, bool isFolderKept)
        {
            var name = unchecked((uint)marker.Name);
            bool? isNamedKept = _always.Contains(name) ? withShared : _sometimes.Contains(name) ? used.Contains(name) : null;
            bool isKept;
            if (marker.Children.Count > 0)
            {
                // The scripts leave out some spawns and bases, which no mode uses.
                var areChildrenKept = isNamedKept ?? (isFolderKept && !IsForModes(marker));
                isKept = marker.Children.Count(child => Visit(child, areChildrenKept)) > 0;
            }
            else
            {
                // One that was just added has no name yet.
                isKept = isNamedKept ?? (isFolderKept || name == 0);
            }
            if (!isKept)
            {
                others.Add(marker);
            }
            return isKept;
        }
    }

    /// <summary>
    /// Whether a folder is for spawns and the like. They depend on the size of the room, unlike the items that only a few
    /// modes leave out.
    /// </summary>
    private bool IsForModes(GeoEffect folder)
    {
        var names = TreeTraversal.Flatten(folder.Children, marker => marker.Children)
            .Select(marker => unchecked((uint)marker.Name))
            .ToHashSet();
        return names.Overlaps(_byRoomSize) && !names.Overlaps(_always);
    }

    private static IEnumerable<uint> FindNames(ScriptCommand command, Gcx document, GameMode mode, bool isSmallRoom)
    {
        var hasNoSnake = command.Kind == SpawnsCommand && Enum.IsDefined(mode) && mode != GameMode.SneakingMission;
        return command.Node.Body
            .Where(option => option.Kind == GclKind.Option)
            .Select(option => (uint)option.Value)
            .Where(option => !(hasNoSnake && SnakeOptions.Contains(option)) &&
                             !(isSmallRoom ? LargeRoomOptions : SmallRoomOptions).Contains(option))
            .SelectMany(option => ReadNames(command, document, option));
    }

    private static IEnumerable<ModeSpawns> FindSpawns(
        IReadOnlyList<ScriptCommand> commands, Gcx document, GameMode mode, bool isSmallRoom)
    {
        var setting = commands.Where(command => command.IsCalled && command.Kind == SpawnsCommand).ToArray();
        return setting.Length == 0
            ? []
            : SpawnOptions
                .Where(option => option.Side != SpawnSide.Snake || mode == GameMode.SneakingMission)
                .Where(option => !setting.Any(command => command.Read(option.Option).Any(IsOnlyKnownInGame)))
                .Select(option => new ModeSpawns(
                    mode,
                    isSmallRoom,
                    option.Side,
                    option.IsRespawn,
                    setting.SelectMany(command => ReadNames(command, document, option.Option)).Distinct().ToArray()));
    }

    private static IEnumerable<ModeObjective> FindObjectives(
        IReadOnlyList<ScriptCommand> commands, Gcx document, GameMode mode, bool isSmallRoom)
    {
        var otherRooms = isSmallRoom ? LargeRoomOptions : SmallRoomOptions;
        return commands
            .Where(command => command.IsCalled)
            .SelectMany(command => ObjectiveOptions
                .Where(option => !otherRooms.Contains(option))
                .SelectMany(option => ReadNames(command, document, option))
                .Select(marker => new ModeObjective(
                    mode,
                    isSmallRoom,
                    marker,
                    BaseSpawnOptions.SelectMany(option => ReadNames(command, document, option)).Distinct().ToArray())))
            .Concat(GetGoals(mode, isSmallRoom).Select(goal => new ModeObjective(mode, isSmallRoom, goal, [])))
            .DistinctBy(objective => objective.Marker);
    }

    private static bool IsOnlyKnownInGame(GclNode value) =>
        value.Kind != GclKind.Literal && !ScriptWalker.IsNumber(value);

    /// <summary>The names behind an option, which are often in a resource.</summary>
    private static IEnumerable<uint> ReadNames(ScriptCommand command, Gcx document, uint option) => command.Read(option)
        .SelectMany(value => value is { Kind: GclKind.Literal, Type: GclLiteral.Resource }
            ? ReadNames(document, (int)value.Value)
            : [ScriptWalker.GetHash(value)])
        .Where(name => name != 0);

    /// <summary>
    /// A resource with names, four bytes each and a zero behind them. They are big-endian on the PS3 and in stages that
    /// were converted from there, and little-endian in the stages of Arcade. A name has three bytes, so only one fits.
    /// </summary>
    private static uint[] ReadNames(Gcx document, int index)
    {
        var bytes = document.StringDefinitions.ElementAtOrDefault(index)?.Script?.Bytes ?? [];
        if (bytes.Length % sizeof(uint) != 0)
        {
            return [];
        }
        var names = MemoryMarshal.Cast<byte, uint>(bytes).ToArray();
        if (names.All(name => name <= LargestName))
        {
            return names;
        }
        BinaryPrimitives.ReverseEndianness(names, names);
        return names.All(name => name <= LargestName) ? names : [];
    }
}
