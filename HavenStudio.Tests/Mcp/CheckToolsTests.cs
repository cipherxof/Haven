using HavenStudio.Editors.MapCheck;
using HavenStudio.Extensions;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Mcp;

public sealed class CheckToolsTests
{
    private const string Script =
        """
        main {
            chara [07a516] [222222] -model barrel -pos 1 2 3
            command [4ef1f0] \
                -off_init [111111] \
                -off_resp [111111] \
                -def_init [111111] \
                -def_resp [111111]
            if ({
                command [f576c7]
            } == 0) {
                chara 1
            }
        }
        """;

    static CheckToolsTests() => SettingsStore.Current.IsTemporary = true;

    [Fact]
    public void Findings_have_the_ids_of_the_other_tools()
    {
        using var temp = new TempDirectory();
        var folder = temp.GetPath("game/n001a");
        var navigation = NavigationFixtures.Zon();
        // The first link of the second node leads to a node that does not exist.
        navigation[0x24 + 0x84 + 12] = 9;
        MapFixture.WriteStage(folder, Script, GeomFixtures.BuildWithMarkers(
            Endianness.Little, GeomFixtures.Marker(0x111111, 2, new Vector3(1000, 500, 1000))));
        File.WriteAllBytes(Path.Combine(folder, "stage.zon"), navigation);
        GameFixtures.WriteStage(temp, "game/r_sna01_n", ("data.cnf", ".resident\r\n"u8.ToArray()), ("n.geom", [0]));
        AgentTools.Run(folder, async tools =>
        {
            var report = await tools.Checks.CheckMap();

            Assert.Equal((report.Findings.Count(item => item.Severity == "problem"), report.Findings.Count(item => item.Severity == "warning")),
                (report.Problems, report.Warnings));
            var barrel = Assert.Single(report.Findings, item => item.Object != null);
            Assert.Equal(tools.Objects.ListObjects().Objects.Single().Id, barrel.Object);
            Assert.Contains(report.Findings, item => item is { Severity: "warning", Zone: 0, Node: 1 });
            // Nothing of the fixture stops players, so no single spawn is wrong.
            Assert.Contains(report.Findings, item => item.Marker == null && item.Text.Contains("fall out of the map"));
            Assert.Contains(new LightCheck().Name, report.NotChecked.Select(check => check.Name));
            Assert.Contains(new ModelCheck().Name, report.Checked);
            Assert.Empty(tools.Stage.GetStage().Unsaved);

            Assert.Equal("problem", Assert.Single((await tools.Checks.CheckMap(limit: 1)).Findings).Severity);

            await tools.Collision.ImportCollision(WorldToolsTests.WriteFloor(temp), "replace");
            var spawn = tools.Markers.ListMarkers().Markers.Single();
            await tools.Markers.EditMarker(spawn.Id, [-9000, 500, 0]);
            var fall = Assert.Single((await tools.Checks.CheckMap()).Findings, item => item.Marker != null);
            Assert.Equal((spawn.Id, "problem"), (fall.Marker, fall.Severity));
        }, root: temp.GetPath("game"), game: "arcade");
    }
}
