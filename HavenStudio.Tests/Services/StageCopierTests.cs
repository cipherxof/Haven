using System.Text;
using HavenStudio.Services;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Services;

/// <summary>Copying a stage under another name.</summary>
public sealed class StageCopierTests
{
    private const string Stages = "game/o/stage";
    private const string Released = Stages + "/n002a";
    private const string Updated = "game/o/dl/p/stage/n002a";

    [Fact]
    public async Task The_two_folders_of_a_stage_become_one_that_opens_with_the_new_name()
    {
        using var temp = new TempDirectory();
        var stage = WriteOnlineStage(temp);
        var before = Snapshot(temp);

        var folder = await StageCopier.CopyAsync(stage, temp.GetPath(Stages), "my_map", _ => Task.CompletedTask);

        Assert.Equal(temp.GetPath(Stages + "/my_map"), folder);
        var copy = await OpenAsync(folder);
        Assert.Equal(
            [("a.txt", "released"), ("b.txt", "updated"), ("new.txt", "only in the update"), ("plain.txt", "not encrypted")],
            copy.Snapshot!.Files.Select(file => (file.RelativePath, Encoding.UTF8.GetString(copy.ReadAllBytes(file.Path))))
                .Order());
        // Encrypted files stay encrypted, and the others stay as they are.
        Assert.NotEqual("released"u8.ToArray(), File.ReadAllBytes(Path.Combine(folder, "a.txt")));
        Assert.Equal("not encrypted"u8.ToArray(), File.ReadAllBytes(Path.Combine(folder, "plain.txt")));
        Directory.Delete(folder, recursive: true);
        Assert.Equal(before, Snapshot(temp));
    }

    [Fact]
    public async Task Nothing_is_left_when_it_fails_or_is_cancelled()
    {
        using var temp = new TempDirectory();
        var stage = WriteOnlineStage(temp);
        var before = Snapshot(temp);
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAsync<InvalidDataException>(() => StageCopier.CopyAsync(
            stage, temp.GetPath(Stages), "my_map", _ => throw new InvalidDataException()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StageCopier.CopyAsync(
            stage, temp.GetPath(Stages), "my_map", _ => cancellation.CancelAsync(), cancellationToken: cancellation.Token));

        Assert.Equal(before, Snapshot(temp));
        Assert.Equal([temp.GetPath(Released)], Directory.GetDirectories(temp.GetPath(Stages)));
    }

    [Theory]
    [InlineData(Stages, "", "Type a name")]
    [InlineData(Stages, "my map", "can only have")]
    [InlineData(Stages, "../my_map", "can only have")]
    [InlineData("game/o", "stage", "the folder with all stages")]
    [InlineData("game/missing", "my_map", "does not exist")]
    [InlineData(Released, "my_map", "outside the stage")]
    [InlineData(Updated, "my_map", "outside the stage")]
    [InlineData("game/o/dl/p/stage", "my_map", "ignores new stages")]
    [InlineData(Stages, "n002a", "exists already")]
    // The files of the update would be used in place of those of the new map.
    [InlineData(Stages, "n003a", "exists already")]
    public async Task A_place_that_does_not_work_is_refused(string folder, string name, string expected)
    {
        using var temp = new TempDirectory();
        var stage = WriteOnlineStage(temp);
        WriteStage(temp, "game/o/dl/p/stage/n003a", ("a.txt", [1]));
        var before = Snapshot(temp);

        Assert.Contains(expected, StageCopier.FindError(stage, temp.GetPath(folder), name));
        await Assert.ThrowsAsync<InvalidOperationException>(() => StageCopier.CopyAsync(
            stage, temp.GetPath(folder), name, _ => Task.CompletedTask));
        Assert.Equal(before, Snapshot(temp));
    }

    /// <summary>An encrypted stage. The update replaces one file and adds another.</summary>
    private static string WriteOnlineStage(TempDirectory temp)
    {
        var stage = WriteStage(temp, Released,
            ("a.txt", Encrypt("released")),
            ("b.txt", Encrypt("not used any more")),
            ("plain.txt", "not encrypted"u8.ToArray()));
        WriteStage(temp, Updated, ("b.txt", Encrypt("updated")), ("new.txt", Encrypt("only in the update")));
        File.WriteAllBytes(temp.GetPath("game/o/dl/.p"), BuildUpdateList("stage/n002a/b.txt", "stage/n002a/new.txt"));
        return stage;
    }

    private static byte[] Encrypt(string text) =>
        new CryptoService().Encrypt(Encoding.UTF8.GetBytes(text), "stage/n002a");

    private static (string, string)[] Snapshot(TempDirectory temp) => Directory
        .GetFiles(temp.Path, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(path => (path, Convert.ToHexString(File.ReadAllBytes(path))))
        .ToArray();
}
