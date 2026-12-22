using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Formats.Gcl;
using Serilog;

namespace HavenStudio.Services.Scripting;

/// <summary>A published release of the GCL extension.</summary>
public sealed record GclRelease(Version Version, Uri Package, long Size, string? Sha256);

/// <summary>Result of installing a release. The compiler is part of this editor and is not replaced by an update.</summary>
public sealed record GclUpdateResult(Version Version, bool HasCompilerChanges);

/// <summary>
/// Keeps the GCL language data. The editor ships with a pinned release. A newer release can be installed on request,
/// and removed again to return to the pinned one.
/// </summary>
public sealed class GclLanguageStore
{
    private const string LatestReleaseUrl = "https://api.github.com/repos/Zoft123/gcl-vscode/releases/latest";
    private const string PackageRoot = "extension/";
    private const long MaximumPackageSize = 32 * 1024 * 1024;
    private const long MaximumFileSize = 32 * 1024 * 1024;
    private const string CompilerChangedFileName = "compiler-changed";

    /// <summary>Extension files that hold language data, and their names here.</summary>
    private static readonly (string Source, string Target)[] DataFiles =
    [
        ("data/dictionary.txt", GclLanguageData.DictionaryFileName),
        ("data/commands.txt", GclLanguageData.CommandsFileName),
        ("syntaxes/gcl.tmLanguage.json", GclLanguageData.GrammarFileName),
        ("snippets/gcl.json", GclLanguageData.SnippetsFileName),
        ("LICENSE.txt", "LICENSE.txt")
    ];

    /// <summary>
    /// SHA-256 of the extension's compiler sources that Formats/Gcl was ported from, with LF line endings. An update
    /// with other sources may read or write scripts differently.
    /// </summary>
    private static readonly (string Source, string Sha256)[] PortedSources =
    [
        ("lib/gcx.js", "9132bec1ff8d55b7b60be343f9b02c03f4e4c28c37e63a57600603dff15ad7f6"),
        ("lib/gcltext.js", "9a8c87d6c5e2edc928525e7fcf0eb942d9c9f783caeeaa79e7df64cff6fa02fd")
    ];

    private static readonly ILogger Log = Serilog.Log.ForContext<GclLanguageStore>();
    private static readonly Lazy<GclLanguageStore> LazyCurrent = new(() => new GclLanguageStore(AppPaths.LanguageData));

    private readonly string _folder;
    private readonly Lazy<GclLanguageData> _pinned = new(GclLanguageData.LoadPinned);
    private readonly Lock _lock = new();
    private GclLanguageData? _data;
    private GclNames? _names;
    private IReadOnlyList<string> _extraWords = [];
    private IReadOnlyList<KeyValuePair<uint, string>> _extraLabels = [];

    public GclLanguageStore(string folder) => _folder = folder;

    public static GclLanguageStore Current => LazyCurrent.Value;

    /// <summary>Raised on the calling thread after other language data was put in place.</summary>
    public event Action? Changed;

    public Version PinnedVersion => _pinned.Value.Version;
    public bool IsPinned => ReferenceEquals(Data, _pinned.Value);

    /// <summary>True when the installed release was made with a compiler that this editor does not have.</summary>
    public bool HasCompilerChanges => !IsPinned && File.Exists(Path.Combine(_folder, CompilerChangedFileName));

    public GclLanguageData Data
    {
        get
        {
            lock (_lock)
            {
                return _data ??= Load();
            }
        }
    }

    public GclNames Names
    {
        get
        {
            var data = Data;
            lock (_lock)
            {
                return _names ??= new GclNames(data.Words.Concat(_extraWords), data.Labels.Concat(_extraLabels));
            }
        }
    }

    /// <summary>Adds the user's own dictionary and command names.</summary>
    public void AddNames(IEnumerable<string> words, IEnumerable<KeyValuePair<uint, string>> labels)
    {
        lock (_lock)
        {
            _extraWords = words.ToArray();
            _extraLabels = labels.ToArray();
            _names = null;
        }
        Changed?.Invoke();
    }

    public static async Task<GclRelease> GetLatestReleaseAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
        // GitHub refuses requests without a client name.
        request.Headers.UserAgent.ParseAdd("HavenStudio");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await ReadReleaseAsync(stream, cancellationToken);
    }

    public static async Task<GclRelease> ReadReleaseAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        if (!Version.TryParse(root.GetProperty("tag_name").GetString()!.TrimStart('v'), out var version))
        {
            throw new InvalidDataException("The latest release has no version number.");
        }
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (!asset.GetProperty("name").GetString()!.EndsWith(".vsix", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var package = new Uri(asset.GetProperty("browser_download_url").GetString()!);
            if (package.Scheme != Uri.UriSchemeHttps)
            {
                throw new InvalidDataException("The release has no secure download.");
            }
            var digest = asset.TryGetProperty("digest", out var value) ? value.GetString() : null;
            return new GclRelease(
                version,
                package,
                asset.GetProperty("size").GetInt64(),
                digest?.StartsWith("sha256:", StringComparison.Ordinal) == true ? digest["sha256:".Length..] : null);
        }
        throw new InvalidDataException("The latest release has no .vsix package.");
    }

    public async Task<GclUpdateResult> InstallAsync(
        HttpClient client,
        GclRelease release,
        CancellationToken cancellationToken)
    {
        if (release.Size > MaximumPackageSize)
        {
            throw new InvalidDataException("The package is larger than expected.");
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, release.Package);
        request.Headers.UserAgent.ParseAdd("HavenStudio");
        using var response = await client.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(MaximumPackageSize, cancellationToken);
        var package = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (release.Sha256 != null &&
            !release.Sha256.Equals(Convert.ToHexString(SHA256.HashData(package)), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The download is damaged. Try again.");
        }
        return await Task.Run(() => Install(package, release.Version), cancellationToken);
    }

    /// <summary>Installs the data files of a package. Nothing in the package is run.</summary>
    /// <exception cref="InvalidDataException">The package cannot be used. The installed data stays as it was.</exception>
    public GclUpdateResult Install(byte[] package, Version version)
    {
        var staging = _folder + ".new";
        DeleteFolder(staging);
        Directory.CreateDirectory(staging);
        try
        {
            bool hasCompilerChanges;
            using (var archive = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read))
            {
                foreach (var (source, target) in DataFiles)
                {
                    File.WriteAllBytes(Path.Combine(staging, target), ReadEntry(archive, source));
                }
                hasCompilerChanges = PortedSources.Any(file => HashSource(ReadEntry(archive, file.Source)) != file.Sha256);
            }
            File.WriteAllText(Path.Combine(staging, GclLanguageData.VersionFileName), version.ToString());
            if (hasCompilerChanges)
            {
                File.WriteAllText(Path.Combine(staging, CompilerChangedFileName), string.Empty);
            }

            var data = GclLanguageData.LoadFolder(staging);
            DeleteFolder(_folder);
            Directory.Move(staging, _folder);
            Use(data);
            return new GclUpdateResult(version, hasCompilerChanges);
        }
        finally
        {
            DeleteFolder(staging);
        }
    }

    /// <summary>Returns to the release that ships with the editor.</summary>
    public void Revert()
    {
        DeleteFolder(_folder);
        Use(_pinned.Value);
    }

    private void Use(GclLanguageData data)
    {
        lock (_lock)
        {
            _data = data;
            _names = null;
        }
        Changed?.Invoke();
    }

    private GclLanguageData Load()
    {
        if (!Directory.Exists(_folder))
        {
            return _pinned.Value;
        }
        try
        {
            var installed = GclLanguageData.LoadFolder(_folder);
            // A new version of the editor can ship newer data than the user installed earlier.
            return installed.Version > _pinned.Value.Version ? installed : _pinned.Value;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Warning(exception, "The installed GCL language data cannot be used");
            return _pinned.Value;
        }
    }

    private static byte[] ReadEntry(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(PackageRoot + name) ??
            throw new InvalidDataException($"The package has no {name}.");
        if (entry.Length > MaximumFileSize)
        {
            throw new InvalidDataException($"{name} is larger than expected.");
        }
        using var stream = entry.Open();
        var data = new byte[entry.Length];
        stream.ReadExactly(data);
        return data;
    }

    private static string HashSource(byte[] source) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(source).Replace("\r", string.Empty))));

    private static void DeleteFolder(string folder)
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
