using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace HavenStudio.Services.Updates;

/// <param name="Tag">Its name on GitHub, which is only the number.</param>
public sealed record HavenRelease(string Tag, Version Version)
{
    public Uri Page => new(HavenReleases.Address, $"tag/{Tag}");
}

/// <summary>
/// The releases of Haven on GitHub. Only their own pages are asked, over HTTPS. GitHub keeps the files on another host, so
/// a download is forwarded once, to that host and no other. What comes from there counts only with the checksum that
/// github.com has for it.
/// </summary>
public sealed partial class HavenReleases : IDisposable
{
    public static readonly Uri Address = new("https://github.com/cipherxof/Haven/releases/");
    private const string FileHost = "release-assets.githubusercontent.com";
    private const long MaximumPageSize = 4 * 1024 * 1024;
    private const long MaximumPackageSize = 256 * 1024 * 1024;
    /// <summary>How long GitHub may take to answer, or to send the next part of a file.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly HttpClient _client;

    /// <param name="handler">For tests. It must not follow redirects by itself.</param>
    public HavenReleases(HttpMessageHandler? handler = null)
    {
        _client = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = Patience
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("HavenStudio");
    }

    /// <summary>GitHub answers with the address of the newest release. Drafts and early versions do not count.</summary>
    public async Task<HavenRelease> GetLatestAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(new Uri(Address, "latest"), cancellationToken);
        var target = GetRedirect(response);
        var tags = new Uri(Address, "tag/").AbsoluteUri;
        if (target == null || !IsReleasePage(target) || !target.AbsoluteUri.StartsWith(tags, StringComparison.Ordinal))
        {
            throw new InvalidDataException("GitHub did not say which version is the newest.");
        }
        var tag = target.AbsoluteUri[tags.Length..];
        return ReleaseTag().IsMatch(tag) && Version.TryParse(tag, out var version)
            ? new HavenRelease(tag, version)
            : throw new InvalidDataException($"The newest release has no version number: {tag}");
    }

    /// <summary>Loads a file of a release. Nothing is left when it is not the file that github.com has a checksum for.</summary>
    public async Task DownloadAsync(
        HavenRelease release, string file, string target, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var checksum = await GetChecksumAsync(release, file, cancellationToken);
        using var forward = await SendAsync(new Uri(Address, $"download/{release.Tag}/{file}"), cancellationToken);
        if (GetRedirect(forward) is not { } place || !IsHttps(place, FileHost))
        {
            throw new InvalidDataException("GitHub forwards the download to a place that Haven does not know.");
        }
        using var response = await _client.GetAsync(place, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        // Another redirect is not a success either.
        response.EnsureSuccessStatusCode();
        try
        {
            if (!checksum.Equals(await SaveAsync(response.Content, target, progress, cancellationToken), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The download is damaged. Try again.");
            }
        }
        catch
        {
            File.Delete(target);
            throw;
        }
    }

    /// <returns>The SHA-256 of what was saved.</returns>
    private static async Task<string> SaveAsync(
        HttpContent content, string target, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var size = content.Headers.ContentLength;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await using var source = await content.ReadAsStreamAsync(cancellationToken);
        await using var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
        var buffer = new byte[128 * 1024];
        long saved = 0;
        while (true)
        {
            stalled.CancelAfter(Patience);
            var count = await source.ReadAsync(buffer, stalled.Token);
            if (count == 0)
            {
                return Convert.ToHexString(hash.GetHashAndReset());
            }
            saved += count;
            if (saved > MaximumPackageSize)
            {
                throw new InvalidDataException("The download is larger than expected.");
            }
            hash.AppendData(buffer, 0, count);
            await file.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            if (size > 0)
            {
                progress?.Report(Math.Min(1, (double)saved / size.Value));
            }
        }
    }

    /// <summary>The list of the files of a release, which its page loads as well, has a checksum for each.</summary>
    private async Task<string> GetChecksumAsync(HavenRelease release, string file, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(new Uri(Address, $"expanded_assets/{release.Tag}"), cancellationToken);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(MaximumPageSize, cancellationToken);
        var page = await response.Content.ReadAsStringAsync(cancellationToken);

        var downloads = new Uri(Address, "download/").AbsolutePath;
        var start = page.IndexOf($"\"{downloads}{release.Tag}/{file}\"", StringComparison.Ordinal);
        if (start < 0)
        {
            throw new InvalidDataException($"Version {release.Tag} has no file for this system.");
        }
        // The checksum of the next file must not be taken for this one.
        var end = page.IndexOf($"\"{downloads}", start + 1, StringComparison.Ordinal);
        var match = Checksum().Match(end < 0 ? page[start..] : page[start..end]);
        return match.Success
            ? match.Groups[1].Value
            : throw new InvalidDataException("GitHub shows no checksum for the download, so it cannot be trusted.");
    }

    private Task<HttpResponseMessage> SendAsync(Uri address, CancellationToken cancellationToken) => IsReleasePage(address)
        ? _client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
        : throw new InvalidOperationException($"{address} is not a page of the releases of Haven.");

    private static Uri? GetRedirect(HttpResponseMessage response) =>
        response.StatusCode is HttpStatusCode.Found or HttpStatusCode.MovedPermanently or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect &&
        response.Headers.Location is { IsAbsoluteUri: true } target
            ? target
            : null;

    private static bool IsReleasePage(Uri address) =>
        IsHttps(address, Address.Host) && address.AbsolutePath.StartsWith(Address.AbsolutePath, StringComparison.Ordinal);

    private static bool IsHttps(Uri address, string host) =>
        address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0 && address.Host == host;

    public void Dispose() => _client.Dispose();

    [GeneratedRegex(@"^\d{1,5}(\.\d{1,5}){1,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseTag();

    [GeneratedRegex("sha256:([0-9a-fA-F]{64})(?![0-9a-fA-F])", RegexOptions.CultureInvariant)]
    private static partial Regex Checksum();
}
