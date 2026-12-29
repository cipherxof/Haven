using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using HavenStudio.Services.Updates;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Services;

public sealed class UpdateTests
{
    private const string Pages = "https://github.com/cipherxof/Haven/releases/";
    private const string Files = "https://release-assets.githubusercontent.com/github-production-release-asset/1/2?sp=r";
    private static readonly Version Ours = typeof(AppUpdate).Assembly.GetName().Version!;
    private static readonly string OurTag = Ours.ToString(3);
    private static readonly HavenRelease Release = new("9.8.7", new Version(9, 8, 7));

    [Fact]
    public async Task The_newest_version_is_where_GitHub_forwards_to()
    {
        var github = new GitHub { [Pages + "latest"] = Forward(Pages + "tag/9.8.7") };
        using var releases = new HavenReleases(github);

        var latest = await releases.GetLatestAsync(default);

        Assert.Equal(Release, latest);
        Assert.Equal(Pages + "tag/9.8.7", latest.Page.AbsoluteUri);
        Assert.Equal([Pages + "latest"], github.Asked);
    }

    [Theory]
    [InlineData("http://github.com/cipherxof/Haven/releases/tag/9.8.7")]
    [InlineData("https://github.com.example.org/cipherxof/Haven/releases/tag/9.8.7")]
    [InlineData("https://example.org/cipherxof/Haven/releases/tag/9.8.7")]
    [InlineData("https://github.com:8443/cipherxof/Haven/releases/tag/9.8.7")]
    [InlineData("https://someone@github.com/cipherxof/Haven/releases/tag/9.8.7")]
    [InlineData("https://github.com/someone/Haven/releases/tag/9.8.7")]
    [InlineData("https://github.com/cipherxof/Haven/releases/tag/../../../../someone/Haven/releases/tag/9.8.7")]
    [InlineData("https://github.com/cipherxof/Haven/releases/tag/9.8.7/more")]
    [InlineData("https://github.com/cipherxof/Haven/releases/tag/nightly")]
    [InlineData("https://github.com/cipherxof/Haven/releases")]
    [InlineData("/cipherxof/Haven/releases/tag/9.8.7")]
    public async Task Only_a_release_of_Haven_on_GitHub_counts(string target)
    {
        var github = new GitHub { [Pages + "latest"] = Forward(target) };
        using var releases = new HavenReleases(github);

        await Assert.ThrowsAsync<InvalidDataException>(() => releases.GetLatestAsync(default));
        Assert.Equal([Pages + "latest"], github.Asked);
    }

    [Fact]
    public async Task A_download_is_forwarded_once_and_checked()
    {
        using var temp = new TempDirectory();
        byte[] package = [.. Enumerable.Range(0, 300_000).Select(index => (byte)(index * 7))];
        var github = WithPackage(Release.Tag, package);
        using var releases = new HavenReleases(github);
        var seen = new List<double>();

        await releases.DownloadAsync(Release, "win-x64.zip", temp.GetPath("package.zip"), new ProgressList(seen), default);

        Assert.Equal(package, File.ReadAllBytes(temp.GetPath("package.zip")));
        Assert.Equal([Pages + "expanded_assets/9.8.7", Pages + "download/9.8.7/win-x64.zip", Files], github.Asked);
        Assert.Equal(1, seen[^1]);
        Assert.Equal(seen.Order(), seen);
    }

    [Theory]
    [InlineData("https://example.org/win-x64.zip")]
    [InlineData("http://release-assets.githubusercontent.com/win-x64.zip")]
    [InlineData("https://raw.githubusercontent.com/win-x64.zip")]
    [InlineData("https://release-assets.githubusercontent.com.example.org/win-x64.zip")]
    [InlineData("https://release-assets.githubusercontent.com:8443/win-x64.zip")]
    public async Task A_download_from_another_place_is_not_even_asked_for(string place)
    {
        using var temp = new TempDirectory();
        var github = WithPackage(Release.Tag, [1, 2, 3]);
        github[Pages + "download/9.8.7/win-x64.zip"] = Forward(place);
        using var releases = new HavenReleases(github);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            releases.DownloadAsync(Release, "win-x64.zip", temp.GetPath("package.zip"), null, default));

        Assert.DoesNotContain(place, github.Asked);
        Assert.False(File.Exists(temp.GetPath("package.zip")));
    }

    [Fact]
    public async Task The_host_of_the_files_cannot_forward_or_change_a_download()
    {
        using var temp = new TempDirectory();
        var github = WithPackage(Release.Tag, [1, 2, 3]);
        using var releases = new HavenReleases(github);

        github[Files] = Forward("https://example.org/win-x64.zip");
        await Assert.ThrowsAsync<HttpRequestException>(Download);
        github[Files] = () => Content([1, 2, 4]);
        await Assert.ThrowsAsync<InvalidDataException>(Download);

        Assert.DoesNotContain(github.Asked, address => address.Contains("example.org"));
        Assert.False(File.Exists(temp.GetPath("package.zip")));

        Task Download() => releases.DownloadAsync(Release, "win-x64.zip", temp.GetPath("package.zip"), null, default);
    }

    [Fact]
    public async Task A_file_without_a_checksum_of_its_own_is_not_loaded()
    {
        using var temp = new TempDirectory();
        var github = WithPackage(Release.Tag, [1, 2, 3]);
        using var releases = new HavenReleases(github);

        // The only checksum belongs to the next file.
        github[Pages + "expanded_assets/9.8.7"] = Text(
            Asset("9.8.7", "win-x64.zip", null) + Asset("9.8.7", "linux-x64.zip", Checksum([1, 2, 3])));
        await Assert.ThrowsAsync<InvalidDataException>(() => Download("win-x64.zip"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Download("osx-x64.zip"));

        Assert.All(github.Asked, address => Assert.Equal(Pages + "expanded_assets/9.8.7", address));

        Task Download(string file) => releases.DownloadAsync(Release, file, temp.GetPath("package.zip"), null, default);
    }

    [Fact]
    public void An_update_takes_the_place_of_the_old_files()
    {
        using var temp = new TempDirectory();
        var folder = Installed(temp, ("HavenStudio.dll", "old"), ("zh-Hans/text.dll", "old"), ("dictionary.txt", "mine"),
            ("commands.txt", "same"), ("logs/today.txt", "log"));
        Write(folder.NewVersion, ("HavenStudio.dll", "new"), ("zh-Hans/text.dll", "new"), ("dictionary.txt", "new"),
            ("commands.txt", "same"), ("added/library.dll", "new"));

        folder.Install();
        folder.Delete();

        Assert.Equal(
            ["HavenStudio.dll: new", "added/library.dll: new", "commands.txt: same", "dictionary.txt.previous: mine",
             "dictionary.txt: new", "logs/today.txt: log", "zh-Hans/text.dll: new"],
            Read(folder.Application));
    }

    [Fact]
    public void An_update_that_fails_changes_nothing()
    {
        using var temp = new TempDirectory();
        (string, string)[] files = [("HavenStudio.dll", "old"), ("a.dll", "old"), ("z/z.dll", "old"), ("in the way/file", "old")];
        var folder = Installed(temp, files);
        var before = Read(folder.Application);
        // A file cannot be written where a folder is.
        Write(folder.NewVersion, ("HavenStudio.dll", "new"), ("a.dll", "new"), ("z/z.dll", "new"), ("b.dll", "new"), ("in the way", "new"));

        Assert.ThrowsAny<Exception>(folder.Install);
        folder.Delete();

        Assert.Equal(before, Read(folder.Application));
    }

    [Fact]
    public void The_old_files_of_an_interrupted_update_are_not_deleted()
    {
        using var temp = new TempDirectory();
        var folder = Installed(temp, (".update/backup/HavenStudio.dll", "old"));

        Assert.Throws<IOException>(folder.Clear);

        Assert.Equal([".update/backup/HavenStudio.dll: old"], Read(folder.Application));
    }

    [Fact]
    public void A_package_has_to_be_the_version_that_it_was_offered_as()
    {
        using var temp = new TempDirectory();
        var folder = Installed(temp);

        Unpack(Package(), Ours);
        Assert.True(File.Exists(Path.Combine(folder.NewVersion, UpdateFolder.ProgramName)));
        Assert.Throws<InvalidDataException>(() => Unpack(Package(), new Version(9, 8, 7)));
        Assert.Throws<InvalidDataException>(() => Unpack(Zip(("HavenStudio/readme.txt", "text"u8.ToArray())), Ours));
        Assert.Throws<IOException>(() => Unpack(Zip(("../../outside.txt", "text"u8.ToArray())), Ours));
        Assert.False(File.Exists(temp.GetPath("outside.txt")));

        void Unpack(byte[] package, Version version)
        {
            folder.Clear();
            File.WriteAllBytes(folder.Download, package);
            folder.Unpack(version);
        }
    }

    [Fact]
    public void Haven_offers_only_what_is_newer() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var github = new GitHub { [Pages + "latest"] = Forward(Pages + "tag/1.10.0") };
        using var releases = new HavenReleases(github);

        Assert.True((await Check(new Version(1, 9, 0, 0))).IsAvailable);
        var same = await Check(new Version(1, 10, 0, 0));
        Assert.False(same.IsAvailable);
        Assert.Contains("newest", same.Status);
        Assert.False((await Check(new Version(1, 11, 0, 0))).IsAvailable);

        // Without internet, only someone who asked gets to know.
        github[Pages + "latest"] = () => throw new HttpRequestException("No internet");
        Assert.Equal("No internet", (await Check(new Version(1, 9, 0, 0))).Status);
        var quiet = new AppUpdate(releases, new Version(1, 9, 0, 0), temp.Path, "win-x64.zip");
        await quiet.CheckAsync(isQuiet: true, default);
        Assert.Equal((false, "", true), (quiet.IsAvailable, quiet.Status, quiet.CanAct));

        async Task<AppUpdate> Check(Version version)
        {
            var update = new AppUpdate(releases, version, temp.Path, "win-x64.zip");
            await update.CheckAsync(isQuiet: false, default);
            return update;
        }
    });

    [Fact]
    public void A_new_version_waits_in_a_folder_until_it_is_installed() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var folder = Installed(temp, ("HavenStudio.dll", "old"));
        var github = WithPackage(OurTag, Package());
        using var releases = new HavenReleases(github);
        var update = new AppUpdate(releases, new Version(0, 0, 1, 0), folder.Application, "win-x64.zip");
        Assert.False(await update.PrepareAsync(default));
        await update.CheckAsync(isQuiet: true, default);

        Assert.True(await update.PrepareAsync(default));

        Assert.True(File.Exists(Path.Combine(folder.NewVersion, "HavenStudio.dll")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(folder.Application, "HavenStudio.dll")));
        // It is not loaded twice.
        var asked = github.Asked.Count;
        Assert.True(await update.PrepareAsync(default));
        Assert.Equal(asked, github.Asked.Count);

        // Someone who does not want it now gets the space back.
        await update.ForgetDownloadAsync();
        Assert.Equal(["HavenStudio.dll: old"], Read(folder.Application));
        Assert.True(update.IsAvailable);

        // A damaged download leaves nothing behind.
        github[Files] = () => Content([1, 2, 3]);
        var damaged = new AppUpdate(releases, new Version(0, 0, 1, 0), folder.Application, "win-x64.zip");
        await damaged.CheckAsync(isQuiet: true, default);
        Assert.False(await damaged.PrepareAsync(default));
        Assert.Contains("damaged", damaged.Status);
        Assert.Equal(["HavenStudio.dll: old"], Read(folder.Application));
    });

    [Fact]
    public void Options_of_an_update_are_not_taken_for_a_stage()
    {
        using var temp = new TempDirectory();

        Assert.False(UpdateInstaller.TryRun(["/stages/n001a"]));
        Assert.False(UpdateInstaller.TryRun([]));
        Assert.Equal(["/stages/n001a"], UpdateInstaller.Finish(["/stages/n001a"], temp.Path, out var none));
        Assert.Null(none);
        Assert.Equal(["/stages/n001a"], UpdateInstaller.Finish(["--updated", "/stages/n001a"], temp.Path, out none));
        Assert.Null(none);
        Assert.Empty(UpdateInstaller.Finish(["--update-failed", "The disk is full."], temp.Path, out var problem));
        Assert.Equal("The disk is full.", problem);
    }

    private static GitHub WithPackage(string tag, byte[] package) => new()
    {
        [Pages + "latest"] = Forward(Pages + $"tag/{tag}"),
        [Pages + $"expanded_assets/{tag}"] = Text(
            Asset(tag, "linux-x64.zip", new string('0', 64)) + Asset(tag, "win-x64.zip", Checksum(package))),
        [Pages + $"download/{tag}/win-x64.zip"] = Forward(Files),
        [Files] = () => Content(package)
    };

    /// <summary>A file as the page of a release lists it.</summary>
    private static string Asset(string tag, string file, string? checksum) =>
        $"<li><a href=\"/cipherxof/Haven/releases/download/{tag}/{file}\" rel=\"nofollow\"><span>{file}</span></a>" +
        (checksum == null ? "</li>" : $"<span class=\"Truncate-text\">sha256:{checksum}</span></li>\n");

    private static string Checksum(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static byte[] Package() => Zip(
        ($"HavenStudio/{UpdateFolder.ProgramName}", "program"u8.ToArray()),
        ("HavenStudio/HavenStudio.dll", File.ReadAllBytes(typeof(AppUpdate).Assembly.Location)));

    private static byte[] Zip(params (string Name, byte[] Data)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach (var (name, data) in files)
            {
                using var entry = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
                entry.Write(data);
            }
        }
        return stream.ToArray();
    }

    private static UpdateFolder Installed(TempDirectory temp, params (string Name, string Text)[] files)
    {
        var application = temp.GetPath("a/b/Haven");
        Directory.CreateDirectory(application);
        Write(application, files);
        return new UpdateFolder(application);
    }

    private static void Write(string folder, params (string Name, string Text)[] files)
    {
        foreach (var (name, text) in files)
        {
            var path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
    }

    private static string[] Read(string folder) => Directory
        .EnumerateFiles(folder, "*", SearchOption.AllDirectories)
        .Select(path => $"{Path.GetRelativePath(folder, path).Replace('\\', '/')}: {File.ReadAllText(path)}")
        .Order(StringComparer.Ordinal)
        .ToArray();

    private static Func<HttpResponseMessage> Forward(string target) => () =>
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.TryAddWithoutValidation("Location", target);
        return response;
    };

    private static Func<HttpResponseMessage> Text(string text) => () =>
        new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) };

    private static HttpResponseMessage Content(byte[] data) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };

    private sealed class ProgressList(List<double> seen) : IProgress<double>
    {
        public void Report(double value) => seen.Add(value);
    }

    /// <summary>Answers for all addresses, and knows which ones were asked for.</summary>
    private sealed class GitHub : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _answers = [];

        public List<string> Asked { get; } = [];

        public Func<HttpResponseMessage> this[string address]
        {
            set => _answers[address] = value;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = request.RequestUri!.AbsoluteUri;
            Asked.Add(address);
            return Task.FromResult(_answers.TryGetValue(address, out var answer)
                ? answer()
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
