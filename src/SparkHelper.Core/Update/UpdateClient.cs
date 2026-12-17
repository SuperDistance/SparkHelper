using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace SparkHelper.Core.Update;

/// <summary>A file attached to a release. <see cref="Sha256"/> is the digest GitHub reports for it, when it reports one.</summary>
public sealed record ReleaseAsset(string Name, string Url, long Size, string? Sha256);

/// <summary>The newest published release that is not a pre-release.</summary>
public sealed record ReleaseInfo(ReleaseVersion Version, string Tag, string Title, string Notes, string PageUrl, DateTimeOffset? Published, IReadOnlyList<ReleaseAsset> Assets);

public enum UpdateState { UpToDate, Available, Unknown }

/// <summary>What a check found. <see cref="Problem"/> says why the answer is unknown (no connection, no release yet).</summary>
public sealed record UpdateCheck(UpdateState State, ReleaseVersion? Installed, ReleaseInfo? Latest, string? Problem = null);

/// <summary>
/// Asks GitHub for the project's latest release and downloads its ZIP. The only hosts contacted are api.github.com and
/// github.com (which redirects downloads to GitHub's file servers). Nothing about the machine is sent besides the
/// installed version in the User-Agent header.
/// </summary>
public sealed class UpdateClient : IDisposable
{
    public const string ProjectUrl = "https://github.com/SuperDistance/SparkHelper";
    public const string ReleasesUrl = ProjectUrl + "/releases";
    /// <summary>Where the latest release is asked for.</summary>
    public static string LatestReleaseApi => TestBase is null ? "https://api.github.com/repos/SuperDistance/SparkHelper/releases/latest" : TestBase + "/latest.json";
    /// <summary>Release files are only fetched from the project's own release downloads.</summary>
    public static string DownloadPrefix => TestBase is null ? ProjectUrl + "/releases/download/" : TestBase + "/download/";

    /// <summary>
    /// The page to open for a release: <paramref name="pageUrl"/> (GitHub's html_url) when it is a release page of this
    /// project, otherwise <see cref="ReleasesUrl"/>. A plain prefix test also let through a look-alike repository
    /// ("SparkHelper-x"), so this checks the parsed URL: https on github.com, the project path followed by
    /// "/releases/" (owner and repository compared ignoring case, as GitHub does), no user info, port, query or
    /// fragment, and a tail of plain path characters without "..".
    /// </summary>
    public static string ReleasePageOrList(string? pageUrl)
    {
        const string releases = "/SuperDistance/SparkHelper/releases/";
        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort
            || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0
            || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || !uri.AbsolutePath.StartsWith(releases, StringComparison.OrdinalIgnoreCase))
            return ReleasesUrl;
        string tail = uri.AbsolutePath[releases.Length..];
        bool plain = tail.Length > 0 && !tail.Contains("..", StringComparison.Ordinal)
            && tail.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+' or '/');
        return plain ? uri.AbsoluteUri : ReleasesUrl;
    }

    /// <summary>
    /// Debug builds only: SPARKHELPER_UPDATE_TEST_BASE=http://127.0.0.1:PORT makes the updater use a test server on
    /// this machine instead of GitHub (CONTRIBUTING.md, "Testing the updater"). Release builds ignore the variable.
    /// </summary>
    static string? TestBase
    {
        get
        {
#if DEBUG
            if (Environment.GetEnvironmentVariable("SPARKHELPER_UPDATE_TEST_BASE") is { Length: > 0 } value
                && Uri.TryCreate(value, UriKind.Absolute, out var u) && u.IsLoopback) return value.TrimEnd('/');
#endif
            return null;
        }
    }
    /// <summary>No release ZIP is near this size; a larger download is refused.</summary>
    public const long MaxDownloadBytes = 600L * 1024 * 1024;

    readonly HttpClient _http;

    public UpdateClient(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SparkHelper", InstalledVersion?.ToString() ?? "0"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    /// <summary>The running build's version, from the assembly's informational version ("0.3.0+5ca31ca…").</summary>
    public static ReleaseVersion? InstalledVersion =>
        ReleaseVersion.TryParse((Assembly.GetEntryAssembly() ?? typeof(UpdateClient).Assembly)
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion, out var v) ? v : null;

    public async Task<UpdateCheck> CheckAsync(ReleaseVersion? installed, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.GetAsync(LatestReleaseApi, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new(UpdateState.Unknown, installed, null, "GitHub lists no published release for SparkHelper.");
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                return new(UpdateState.Unknown, installed, null, "GitHub is limiting requests from this network. Try again in an hour.");
            if (!response.IsSuccessStatusCode)
                return new(UpdateState.Unknown, installed, null, $"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase}.");
            string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (ParseRelease(json) is not { } latest)
                return new(UpdateState.Unknown, installed, null, "GitHub's answer did not describe a release.");
            bool newer = installed is not { } have || latest.Version > have;
            return new(newer ? UpdateState.Available : UpdateState.UpToDate, installed, latest);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            return new(UpdateState.Unknown, installed, null, e is TaskCanceledException ? "GitHub did not answer in time." : $"Could not reach GitHub: {e.Message}");
        }
    }

    /// <summary>Reads GitHub's release JSON. Null for a draft, a pre-release, an unreadable tag or malformed JSON.</summary>
    public static ReleaseInfo? ParseRelease(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (Flag(root, "draft") || Flag(root, "prerelease")) return null;
            string tag = Text(root, "tag_name");
            if (!ReleaseVersion.TryParse(tag, out var version) || version.IsPrerelease) return null;
            var assets = new List<ReleaseAsset>();
            if (root.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var a in list.EnumerateArray())
                {
                    string name = Text(a, "name"), url = Text(a, "browser_download_url"), digest = Text(a, "digest");
                    if (name.Length == 0 || url.Length == 0) continue;
                    long size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out long n) ? n : 0;
                    assets.Add(new(name, url, size, digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : null));
                }
            DateTimeOffset? published = DateTimeOffset.TryParse(Text(root, "published_at"), out var p) ? p : null;
            string title = Text(root, "name");
            return new(version, tag, title.Length > 0 ? title : $"SparkHelper {version}", Text(root, "body"), Text(root, "html_url"), published, assets);
        }
        catch (JsonException) { return null; }

        static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    }

    /// <summary>The ZIP for this machine: the self-contained one, or the smaller "-fx" one for an install that uses the shared .NET runtime.</summary>
    public static ReleaseAsset? PickPackage(ReleaseInfo release, bool selfContained, string architecture = "arm64")
    {
        string name = $"SparkHelper-{release.Version}-win-{architecture}{(selfContained ? "" : "-fx")}.zip";
        return release.Assets.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && IsProjectDownload(a.Url));
    }

    public static bool IsProjectDownload(string url) =>
        url.StartsWith(DownloadPrefix, StringComparison.Ordinal) && Uri.TryCreate(url, UriKind.Absolute, out var u)
        && (u.Scheme == Uri.UriSchemeHttps || (TestBase is not null && u.IsLoopback));

    /// <summary>
    /// The SHA-256 the release states for <paramref name="package"/>: GitHub's digest for the file, or else its line in
    /// the release's SHA256SUMS.txt. Null when the release states none.
    /// </summary>
    public async Task<string?> ExpectedHashAsync(ReleaseInfo release, ReleaseAsset package, CancellationToken ct = default)
    {
        if (package.Sha256 is { Length: 64 } digest) return digest;
        var sums = release.Assets.FirstOrDefault(a => a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) && IsProjectDownload(a.Url));
        if (sums is null || sums.Size > 64 * 1024) return null;
        string text = await _http.GetStringAsync(sums.Url, ct).ConfigureAwait(false);
        return HashFromSums(text, package.Name);
    }

    /// <summary>Finds a file's hash in sha256sum output ("&lt;hash&gt;  name" or "&lt;hash&gt; *name").</summary>
    public static string? HashFromSums(string sums, string fileName)
    {
        foreach (string raw in sums.Split('\n'))
        {
            string line = raw.Trim();
            int space = line.IndexOf(' ');
            if (space != 64) continue;
            string name = line[space..].Trim().TrimStart('*');
            if (name.Equals(fileName, StringComparison.OrdinalIgnoreCase) && line[..64].All(Uri.IsHexDigit)) return line[..64].ToLowerInvariant();
        }
        return null;
    }

    /// <summary>
    /// Downloads <paramref name="package"/> to <paramref name="file"/> and checks it against <paramref name="expectedSha256"/>.
    /// A wrong hash or size deletes the file and throws <see cref="InvalidDataException"/>.
    /// </summary>
    public async Task DownloadAsync(ReleaseAsset package, string expectedSha256, string file, IProgress<(long Done, long Total)>? progress = null, CancellationToken ct = default)
    {
        if (!IsProjectDownload(package.Url)) throw new InvalidDataException("The release file is not hosted in the project's releases.");
        if (package.Size is <= 0 or > MaxDownloadBytes) throw new InvalidDataException("The release file has an unexpected size.");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try
        {
            using var response = await _http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long done = 0;
            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var target = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    done += read;
                    if (done > package.Size) throw new InvalidDataException("The download is larger than the release says.");
                    sha.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    progress?.Report((done, package.Size));
                }
            }
            if (done != package.Size) throw new InvalidDataException("The download is incomplete.");
            string actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            if (!actual.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The downloaded file does not match the release's SHA-256 checksum. Nothing was installed.");
        }
        catch
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    public void Dispose() => _http.Dispose();
}
