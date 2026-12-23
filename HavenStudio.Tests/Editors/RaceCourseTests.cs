using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Extensions;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Geo;
using HavenStudio.Services.Scripting;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Editors;

public sealed class RaceCourseTests
{
    private const string Script = """
        main {
            if ({
                command [f576c7]
            } == 16) {
                command foreach \
                    -argc 1 \
                    -repeat 5 \
                    -data start_a start_b missing gate_2 gate_3 \
                    -exec {
                        command [2b1307] \
                            -prop $arg1
                    }
                command [e1a01c] \
                    -goalA 3 \
                    -goalB 2
                command [a52c7f] \
                    -base 0 \
                    -link 1 2
                command [a52c7f] \
                    -base 1 \
                    -link 0 9
            }
        }
        """;

    [Fact]
    public void Linked_checkpoints_are_never_the_next_goal()
    {
        var course = RaceCourse.Find(ScriptWalker.Walk(ScriptText.Compile(Script), GclLanguageStore.Current.Names));

        Assert.Equal(new[] { "start_a", "start_b", "missing", "gate_2", "gate_3" }.Select(name => GclNames.Hash(name)), course.Checkpoints);
        var lines = course.GetLines(4);
        Assert.Equal([(0, 1), (0, 2), (1, 0)], Of(RaceLineKind.Link));
        Assert.Equal([(0, 3), (1, 2), (1, 3), (2, 0), (2, 1), (2, 3), (3, 0), (3, 1), (3, 2)], Of(RaceLineKind.NextGoal));
        Assert.Equal([(0, 3)], Of(RaceLineKind.FirstRedGoal));
        Assert.Equal([(1, 2)], Of(RaceLineKind.FirstBlueGoal));
        // A goal without a checkpoint is not drawn.
        Assert.DoesNotContain(course.GetLines(3), line => line.Kind == RaceLineKind.FirstRedGoal);

        (int, int)[] Of(RaceLineKind kind) => lines.Where(line => line.Kind == kind).Select(line => (line.From, line.To)).ToArray();
    }

    [Fact]
    public void Course_is_on_the_map_in_race_mission_only() => MapFixture.Run(
        Script,
        GeomFixtures.BuildWithMarkers(
            EndianBinaryReader.DefaultEndianness, Marker("gate_3", 3), Marker("start_a", 0), Marker("start_b", 1), Marker("gate_2", 2)),
        async (map, _, collision) =>
        {
            await Choose(GameMode.Deathmatch);
            Assert.False(map.HasRaceCourse);
            Assert.Empty(map.RaceLines);

            await Choose(GameMode.RaceMission);
            Assert.True(map.HasRaceCourse);
            // The game does not count a checkpoint that has no marker.
            Assert.Equal([0, 1, 2, 3], map.RaceCheckpointPositions.Select(position => position.X));
            Assert.DoesNotContain(map.RaceLines, line => line.Kind == RaceLineKind.NextGoal);
            Assert.Contains(new RaceLine(0, 1, RaceLineKind.Link), map.RaceLines);

            map.ShowNextGoals = true;
            map.ShowRaceLinks = false;
            Assert.DoesNotContain(map.RaceLines, line => line.Kind == RaceLineKind.Link);
            Assert.Contains(new RaceLine(0, 3, RaceLineKind.NextGoal), map.RaceLines);
            map.ShowNextGoals = false;
            Assert.Empty(map.RaceLines);

            Assert.Equal(-1, map.SelectedRaceCheckpoint);
            collision.SelectedEffect = collision.Effects[0];
            Assert.Equal(3, map.SelectedRaceCheckpoint);
            collision.Effects[0].SetPosition(50, 0, 0);
            Assert.Equal(50, map.RaceCheckpointPositions.Last().X);

            async Task Choose(GameMode mode)
            {
                map.SelectedGameMode = map.GameModes.Single(option => option.Mode == mode);
                await MapFixture.Pump(map.GameModeUpdateTask);
            }
        });

    private static GeoEffect Marker(string name, float x) => GeomFixtures.Marker(GclNames.Hash(name), 2, new Vector3(x, 0, 0));
}
