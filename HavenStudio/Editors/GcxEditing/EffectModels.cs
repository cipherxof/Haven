using System;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Geo;
using OpenTK.Mathematics;

namespace HavenStudio.Editors.GcxEditing;

/// <summary>A model that the game shows at a marker.</summary>
/// <param name="Height">How far above the marker it is.</param>
/// <param name="IsTurned">Whether it is turned like the marker.</param>
/// <param name="Glow">The colour of a model that the game draws as a glowing figure, without its textures.</param>
public sealed record EffectModel(
    uint Hash,
    float Height = 0,
    bool IsTurned = false,
    Vector3? Glow = null);

/// <summary>
/// The models that the game shows at the markers of a stage, such as its targets, goals and items. The script only names
/// the markers. Which model a command uses, and where, comes from the code of the game.
/// </summary>
public sealed class EffectModels
{
    private const uint ItemCommand = 0x0A0828;
    private const uint CaptureCommand = 0x43F375;
    private const uint RescueCommand = 0x3B098B;
    private const uint TeamSneakingCommand = 0x085690;
    private const uint IntervalCommand = 0x04B041;
    private const uint BombCommand = 0x79146E;
    private const uint SoloCaptureCommand = 0x4B301D;
    private const uint RaceCommand = 0x75229F;
    private const uint BaseCommand = 0xBE7AF5; // NewRepressBase
    private const uint HomeCommand = 0xBED7A5; // RepressHome
    private const uint DollCommand = 0x4C36AB; // NewNetDoll
    private const uint ClaymoreCommand = 0xEA81AB; // NewBulletClaymoreGCL
    private const uint BoxesCommand = 0xB577CD; // FakeCBox

    private const float ItemHeight = 250;
    private const float TargetHeight = 900;
    private const float SphereHeight = 2300;
    /// <summary>The origin of a body is at its hips.</summary>
    private const float BodyHeight = 1101;
    private const int SleepClaymore = 65;

    private static readonly uint Prop = GclNames.Hash("prop");
    private static readonly uint BaseProp = GclNames.Hash("prp");
    private static readonly uint Props = GclNames.Hash("props");
    private static readonly uint SmallRoomProp = GclNames.Hash("propM");
    private static readonly uint FirstProp = GclNames.Hash("prop0");
    private static readonly uint SecondProp = GclNames.Hash("prop1");
    private static readonly uint RedProp = GclNames.Hash("propA");
    private static readonly uint BlueProp = GclNames.Hash("propB");
    private static readonly uint Id = GclNames.Hash("id");
    private static readonly uint Team = GclNames.Hash("team");
    private static readonly uint Weapon = GclNames.Hash("weapon");
    private static readonly uint WeaponBase = GclNames.Hash("weaponbase");

    private static readonly EffectModel[] Kerotan = [new(GclNames.Hash("kerotan_sk"), TargetHeight, IsTurned: true)];
    private static readonly EffectModel[] GaKo = [new(GclNames.Hash("gako_sk"), TargetHeight, IsTurned: true)];
    private static readonly EffectModel[] TimeBomb = [new(GclNames.Hash("tmbm_put_def"), TargetHeight, IsTurned: true)];
    private static readonly EffectModel[] Doll =
        [new(GclNames.Hash("mgo_base_bounding"), BodyHeight, IsTurned: true, Glow: new Vector3(1, 0.72f, 0.38f))];
    private static readonly EffectModel[] Box = [new(GclNames.Hash("cbox_a_sk"), IsTurned: true)];

    private static readonly EffectModel Sphere = new(GclNames.Hash("mgs2_goal_sphere_sk"), SphereHeight);
    private static readonly EffectModel[] RedGoal = [Sphere, new(GclNames.Hash("mgo2_goal_line_red_sk"))];
    private static readonly EffectModel[] BlueGoal = [Sphere, new(GclNames.Hash("mgo2_goal_line_blue_sk"))];
    private static readonly EffectModel[] Base = [Sphere, new(GclNames.Hash("mgo2_terminal_line_gray_sk"))];
    private static readonly EffectModel RedRing = new(GclNames.Hash("mgo2_terminal_line_red_sk"));
    private static readonly EffectModel BlueRing = new(GclNames.Hash("mgo2_terminal_line_blue_sk"));
    private static readonly EffectModel RedTerminal = new(GclNames.Hash("mgo2_main_t_red_sk"), SphereHeight);
    private static readonly EffectModel BlueTerminal = new(GclNames.Hash("mgo2_main_t_blue_sk"), SphereHeight);

    private static readonly HashSet<int> SmallItems =
        [1, 52, 53, 54, 55, 56, 57, 58, 59, 60, 63, 64, 65, 66, 67, 140];
    private static readonly HashSet<int> LargeItems =
        [17, 18, 20, 23, 24, 25, 26, 30, 31, 35, 37, 38, 39, 41, 42, 43, 44, 50, 73, 113];

    private readonly Dictionary<uint, IReadOnlyList<EffectModel>> _byName = [];
    private readonly Dictionary<uint, IReadOnlyList<EffectModel>> _byFolder = [];

    public static EffectModels Empty { get; } = new();

    public IEnumerable<EffectModel> All => _byName.Values.Concat(_byFolder.Values).SelectMany(models => models).Distinct();

    public static EffectModels Find(IEnumerable<ScriptCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var found = new EffectModels();
        foreach (var command in commands.Where(command => command.IsCalled))
        {
            found.Add(command);
        }
        return found;
    }

    /// <summary>What the game shows at a marker, or nothing.</summary>
    public IReadOnlyList<EffectModel> this[GeoEffect marker, GeoEffect? folder] =>
        _byName.GetValueOrDefault(unchecked((uint)marker.Name)) ??
        (folder == null ? null : _byFolder.GetValueOrDefault(unchecked((uint)folder.Name))) ??
        [];

    /// <summary>What the game shows at a marker that the script names itself, and not only its folder.</summary>
    public IReadOnlyList<EffectModel> this[uint marker] => _byName.GetValueOrDefault(marker) ?? [];

    public bool IsSame(EffectModels other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return AreSame(_byName, other._byName) && AreSame(_byFolder, other._byFolder);

        static bool AreSame(
            Dictionary<uint, IReadOnlyList<EffectModel>> first,
            Dictionary<uint, IReadOnlyList<EffectModel>> second) =>
            first.Count == second.Count &&
            first.All(pair => second.TryGetValue(pair.Key, out var models) && pair.Value.SequenceEqual(models));
    }

    private void Add(ScriptCommand command)
    {
        switch (command.Kind)
        {
            case ItemCommand:
                Show(Prop, [new EffectModel(GetItemModel((int)command.ReadNumber(Id, 0)), ItemHeight)]);
                break;
            case CaptureCommand:
                Show(SmallRoomProp, Kerotan);
                Show(FirstProp, Kerotan);
                Show(SecondProp, GaKo);
                // The teams change sides after each round. These are the goals of the first one.
                ShowGoals(RedGoal, "PRP_RUGBY_GOAL_A0", "PRP_RUGBY_GOAL_A1");
                ShowGoals(BlueGoal, "PRP_RUGBY_GOAL_B0", "PRP_RUGBY_GOAL_B1");
                break;
            case RescueCommand:
                Show(SmallRoomProp, GaKo);
                Show(FirstProp, GaKo);
                ShowGoals(RedGoal, "PRP_RES_GOAL_00", "PRP_RES_GOAL_01");
                break;
            case TeamSneakingCommand:
                Show(SmallRoomProp, GaKo);
                Show(FirstProp, GaKo);
                Show(SecondProp, Kerotan);
                ShowGoals(RedGoal, "PRP_MINI_TEAM_SNEAKING_GOAL_01", "PRP_TEAM_SNEAKING_GOAL_01");
                break;
            case IntervalCommand:
                Show(SmallRoomProp, TimeBomb);
                break;
            case BombCommand:
                Show(Prop, TimeBomb);
                break;
            case SoloCaptureCommand:
                Show(Prop, Kerotan);
                break;
            case RaceCommand:
                Show(RedProp, GaKo);
                Show(BlueProp, Kerotan);
                break;
            case BaseCommand:
                Show(BaseProp, Base);
                break;
            // The goals and starts of the teams move from one to the next, so none of them has a colour of its own.
            case RaceCourse.CheckpointCommand:
                Show(Prop, Base);
                break;
            case HomeCommand:
                var isBlue = command.ReadNumber(Team, 0) == 1;
                var ring = isBlue ? BlueRing : RedRing;
                // Where weapons are changed, there is no terminal.
                Show(BaseProp, command.ReadNumber(WeaponBase, 0) != 0 ? [ring] : [isBlue ? BlueTerminal : RedTerminal, ring]);
                break;
            case DollCommand:
                Show(Prop, Doll);
                break;
            case ClaymoreCommand:
                var model = command.ReadNumber(Weapon, 0) == SleepClaymore ? "smin_put_def_sub" : "m18a_put_def_sub";
                Show(Prop, [new EffectModel(GclNames.Hash(model), IsTurned: true)]);
                break;
            case BoxesCommand:
                foreach (var folder in command.ReadNames(Props))
                {
                    _byFolder.TryAdd(folder, Box);
                }
                break;
        }

        void Show(uint option, IReadOnlyList<EffectModel> models)
        {
            // Without a mode, the first one that uses a marker decides.
            foreach (var name in command.ReadNames(option))
            {
                _byName.TryAdd(name, models);
            }
        }

        // The game knows the goals by name, without the script.
        void ShowGoals(IReadOnlyList<EffectModel> models, params string[] names)
        {
            foreach (var name in names)
            {
                _byName.TryAdd(GclNames.Hash(name), models);
            }
        }
    }

    private static uint GetItemModel(int item) => GclNames.Hash(
        item == 69 ? "maga_put_def_sub" :
        SmallItems.Contains(item) ? "ibox_item_small" :
        LargeItems.Contains(item) ? "ibox_item_large" :
        "ibox_item_mid");
}
