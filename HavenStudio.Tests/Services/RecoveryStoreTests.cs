using System.Security.Cryptography;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Services;

public sealed class RecoveryStoreTests
{
    private const string Stage = "/game/stage/n001a";
    private static readonly WorkspacePath Notes = WorkspacePath.Physical($"{Stage}/notes.txt");

    [Fact]
    public void Work_is_read_as_it_was_kept()
    {
        using var temp = new TempDirectory();
        var archive = $"{Stage}/cache.qar";
        var work = new UnsavedWork(
        [
            // The entry is one of the new archive, so the order matters.
            new(WorkspacePath.Physical(archive), [1, 2], Hash(5)),
            new(WorkspacePath.ArchiveEntry(archive, "a:b/c.mdn"), [3], null),
            new(WorkspacePath.ArchiveEntry(archive, "gone.mdn"), null, Hash(6)),
            new(Notes, [], Hash(7)),
            new(WorkspacePath.Physical($"{Stage}/more/notes.txt"), [], Hash(8))
        ], new(WorkspacePath.ArchiveEntry(archive, "s.gcx"), "main {\r\n", "0 s \"é\"\n", true));
        using (var store = new RecoveryStore(temp.Path))
        {
            store.Keep(Stage, work);
        }

        using var next = new RecoveryStore(temp.Path);
        Assert.Null(next.Find("/other/stage/n001a"));
        using var found = next.Find(Stage)!;

        Assert.Equal("n001a", found.StageName);
        Assert.InRange(DateTimeOffset.Now - found.Time, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        Assert.Equal(work.Script, found.Work.Script);
        Assert.Equal(work.Files.Select(Describe), found.Work.Files.Select(Describe));
    }

    [Fact]
    public void Only_changes_are_written()
    {
        using var temp = new TempDirectory();
        using var store = new RecoveryStore(temp.Path);
        store.Keep(Stage, Work([1], [2]));
        var first = ReadTimes();

        store.Keep(Stage, Work([1], [2]));
        Assert.Equal(first, ReadTimes());

        store.Keep(Stage, Work([1], [3]));
        var second = ReadTimes();
        Assert.Equal(first.Count, second.Count);
        Assert.Single(first.Intersect(second), file => file.Key.EndsWith("0.bin"));
        Assert.DoesNotContain(second, file => file.Key.EndsWith(".tmp"));

        store.Keep(Stage, Work());
        Assert.Empty(Directory.GetFileSystemEntries(temp.Path));

        // The lock is open, and has no contents.
        Dictionary<string, DateTime> ReadTimes() => Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories)
            .Where(file => Path.GetFileName(file) != "lock")
            .ToDictionary(file => file, File.GetLastWriteTimeUtc);
    }

    [Fact]
    public void The_latest_work_comes_first_and_every_part_can_be_deleted()
    {
        using var temp = new TempDirectory();
        for (byte content = 1; content <= 2; content++)
        {
            using var store = new RecoveryStore(temp.Path);
            store.Keep(Stage, Work([content]));
            Thread.Sleep(5);
        }
        using var next = new RecoveryStore(temp.Path);

        var latest = next.Find(Stage)!;
        Assert.Equal([2], Assert.Single(latest.Work.Files).Data);
        // Nobody else gets it now.
        var other = next.Find(Stage)!;
        Assert.Equal([1], Assert.Single(other.Work.Files).Data);
        other.Dispose();
        next.Delete(latest);
        other = next.Find(Stage)!;
        Assert.Equal([1], Assert.Single(other.Work.Files).Data);

        next.Continue(other);
        next.Keep(Stage, Work([3]));
        Assert.Null(next.Find(Stage));
        next.Clear();
        Assert.Empty(Directory.GetFileSystemEntries(temp.Path));
    }

    [Fact]
    public void Copies_that_are_not_complete_are_not_offered()
    {
        using var temp = new TempDirectory();
        using (var store = new RecoveryStore(temp.Path))
        {
            store.Keep(Stage, Work([1, 2, 3]));
        }
        var copy = Directory.GetFiles(temp.Path, "*.bin", SearchOption.AllDirectories).Single();
        var list = Path.Combine(Path.GetDirectoryName(copy)!, "work.json");
        using var next = new RecoveryStore(temp.Path);

        // A damaged copy is left alone, because somebody may still get something out of it.
        File.WriteAllBytes(copy, [1, 2]);
        Assert.Null(next.Find(Stage));
        Assert.True(File.Exists(copy));

        File.WriteAllBytes(copy, [1, 2, 3]);
        next.Find(Stage)!.Dispose();

        // Haven ended before it wrote the list for the first time.
        File.Delete(list);
        Assert.Null(next.Find(Stage));
        Assert.False(File.Exists(copy));
    }

    private static UnsavedWork Work(params byte[][] files) => new(files
        .Select((data, index) => new UnsavedFile(WorkspacePath.Physical($"{Stage}/{index}.bin"), data, Hash(9)))
        .ToArray(), null);

    private static byte[] Hash(byte content) => SHA256.HashData([content]);

    private static string Describe(UnsavedFile file) =>
        $"{file.Path} {(file.Data == null ? "deleted" : Convert.ToHexString(file.Data))} {(file.SavedHash == null ? "new" : Convert.ToHexString(file.SavedHash))}";
}
