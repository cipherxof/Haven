using HavenStudio.Extensions;
using HavenStudio.Formats;
using HavenStudio.Formats.Dar;
using HavenStudio.Formats.Qar;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Services;

public sealed class StageFilesTests
{
    private const string Key = "stage/n004a";

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(4099)]
    public void Encrypted_data_is_recognised_by_its_key(int length)
    {
        var crypto = new CryptoService();
        var data = Bytes(length);
        var encrypted = crypto.Encrypt(data, Key);

        Assert.Equal(length + 0x18, encrypted.Length);
        Assert.Equal(data, crypto.TryDecrypt(encrypted, Key));
        Assert.Null(crypto.TryDecrypt(encrypted, "stage/n005a"));
        Assert.Null(crypto.TryDecrypt(data, Key));
    }

    [Theory]
    [InlineData("game/o/stage/n004a")]
    [InlineData("copies/n004a")]
    [InlineData("game/o/dl/p/stage/n004a")]
    public async Task An_encrypted_stage_is_read_decrypted_and_written_encrypted(string folder)
    {
        using var temp = new TempDirectory();
        var stage = Directory.CreateDirectory(temp.GetPath(folder)).FullName;
        var crypto = new CryptoService();
        File.WriteAllBytes(Path.Combine(stage, "data.cnf"), crypto.Encrypt("files"u8, Key));
        File.WriteAllBytes(Path.Combine(stage, "cache.dar"), crypto.Encrypt(Dar(("a.mdn", Bytes(40))), Key));
        File.WriteAllBytes(Path.Combine(stage, "notes.dec"), Bytes(300));
        var catalog = new WorkspaceCatalog(stage, Endianness.Big);
        await catalog.ScanAsync();
        var model = WorkspacePath.ArchiveEntry(Path.Combine(stage, "cache.dar"), "a.mdn");
        var notes = WorkspacePath.Physical(Path.Combine(stage, "notes.dec"));

        Assert.Equal("files"u8.ToArray(), catalog.ReadAllBytes(WorkspacePath.Physical(Path.Combine(stage, "data.cnf"))));
        Assert.Equal(Bytes(40), catalog.ReadAllBytes(model));
        Assert.Equal(Bytes(300), catalog.ReadAllBytes(notes));

        catalog.Replace(model, Bytes(77));
        catalog.Replace(notes, Bytes(10));
        catalog.Create(WorkspacePath.Physical(Path.Combine(stage, "new.zon")), Bytes(5));

        Assert.Equal(Bytes(77), catalog.ReadAllBytes(model));
        Assert.NotNull(crypto.TryDecrypt(File.ReadAllBytes(model.PhysicalPath), Key));
        Assert.Equal(Bytes(10), File.ReadAllBytes(notes.PhysicalPath));
        Assert.Equal(Bytes(5), crypto.TryDecrypt(File.ReadAllBytes(Path.Combine(stage, "new.zon")), Key));
    }

    [Fact]
    public async Task The_collision_gives_the_key_of_a_folder_that_was_renamed()
    {
        using var temp = new TempDirectory();
        var stage = Directory.CreateDirectory(temp.GetPath("o/stage/n004a - Copy")).FullName;
        var crypto = new CryptoService();
        File.WriteAllBytes(Path.Combine(stage, "n004a.geom"), crypto.Encrypt(Bytes(90), Key));
        var catalog = new WorkspaceCatalog(stage, Endianness.Big);
        await catalog.ScanAsync();
        var geometry = WorkspacePath.Physical(Path.Combine(stage, "n004a.geom"));

        Assert.Equal(Bytes(90), catalog.ReadAllBytes(geometry));
        catalog.Replace(geometry, Bytes(20));
        Assert.Equal(Bytes(20), crypto.TryDecrypt(File.ReadAllBytes(geometry.PhysicalPath), Key));
    }

    [Fact]
    public async Task Entries_are_added_to_several_archives_at_once()
    {
        using var temp = new TempDirectory();
        File.WriteAllBytes(temp.GetPath("cache.dar"), Dar(("a.mdn", Bytes(4))));
        File.WriteAllBytes(temp.GetPath("cache.qar"), Qar(("big.txn", Bytes(90)), ("small.txn", Bytes(10))));
        var catalog = new WorkspaceCatalog(temp.Path, Endianness.Big);
        await catalog.ScanAsync();

        catalog.Apply(
        [
            new(WorkspacePath.ArchiveEntry(temp.GetPath("cache.dar"), "b.mdn"), Bytes(6)),
            new(WorkspacePath.ArchiveEntry(temp.GetPath("cache.dar"), "a.mdn"), Bytes(5)),
            new(WorkspacePath.ArchiveEntry(temp.GetPath("cache.qar"), "middle.txn"), Bytes(50)),
            new(WorkspacePath.Physical(temp.GetPath("data.cnf")), Bytes(3))
        ]);

        Assert.Equal(7, catalog.Snapshot!.Files.Count - 1);
        using var dar = File.OpenRead(temp.GetPath("cache.dar"));
        Assert.Equal(
            [new("a.mdn", 5), new("b.mdn", 6)], ArchiveDirectory.TryRead(dar, ".dar", Endianness.Big)!);
        using var qar = File.OpenRead(temp.GetPath("cache.qar"));
        Assert.Equal(
            [new("big.txn", 90), new("middle.txn", 50), new("small.txn", 10)],
            ArchiveDirectory.TryRead(qar, ".qar", Endianness.Big)!);
        Assert.Equal(
            unchecked((int)(0x03000000 | HavenStudio.Utils.String.HashString("middle"))),
            QarFile.Read(qar, Endianness.Big).Entries[1].Info);
        Assert.Equal(3, Directory.GetFiles(temp.Path).Length);
    }

    [Fact]
    public async Task A_failed_batch_changes_nothing()
    {
        using var temp = new TempDirectory();
        var before = Dar(("a.mdn", Bytes(4)));
        File.WriteAllBytes(temp.GetPath("cache.dar"), before);
        var catalog = new WorkspaceCatalog(temp.Path, Endianness.Big);
        await catalog.ScanAsync();

        // The second file cannot be put in place, because a folder has its name.
        Directory.CreateDirectory(temp.GetPath("data.cnf"));
        Assert.ThrowsAny<IOException>(() => catalog.Apply(
        [
            new(WorkspacePath.ArchiveEntry(temp.GetPath("cache.dar"), "b.mdn"), Bytes(6)),
            new(WorkspacePath.Physical(temp.GetPath("data.cnf")), Bytes(3))
        ]));

        Assert.Equal(before, File.ReadAllBytes(temp.GetPath("cache.dar")));
        Assert.Single(Directory.GetFiles(temp.Path));
    }

    [Fact]
    public async Task Originals_are_kept_once_and_can_be_restored()
    {
        using var temp = new TempDirectory();
        var stage = Directory.CreateDirectory(temp.GetPath("game/stage/s01a")).FullName;
        var path = Path.Combine(stage, "s01a.geom");
        File.WriteAllBytes(path, Bytes(20));
        var originals = new OriginalFileStore(temp.GetPath("game"), temp.GetPath("backups"));
        var catalog = new WorkspaceCatalog(stage, Endianness.Big, () => originals);
        await catalog.ScanAsync();

        catalog.Replace(WorkspacePath.Physical(path), Bytes(21));
        catalog.Replace(WorkspacePath.Physical(path), Bytes(22));

        Assert.Equal([path], originals.GetChangedFiles(stage));
        Assert.Empty(originals.GetChangedFiles(temp.GetPath("game/stage/s02a")));
        Assert.Empty(originals.GetChangedFiles(temp.Path));

        originals.Restore(stage);
        Assert.Equal(Bytes(20), File.ReadAllBytes(path));
        Assert.Empty(originals.GetChangedFiles(stage));
    }

    private static byte[] Bytes(int length) => Enumerable.Range(0, length).Select(index => (byte)(index * 7 + length)).ToArray();

    private static byte[] Dar(params (string Name, byte[] Data)[] files)
    {
        var dar = new Dar();
        dar.Entries.AddRange(files.Select(file => new DarEntry(file.Name, file.Data)));
        using var stream = new MemoryStream();
        DarFile.Write(stream, dar);
        return stream.ToArray();
    }

    private static byte[] Qar(params (string Name, byte[] Data)[] files)
    {
        var qar = new Qar();
        foreach (var (name, data) in files)
        {
            qar.Add(name, data);
        }
        using var stream = new MemoryStream();
        QarFile.Write(stream, qar);
        return stream.ToArray();
    }
}
