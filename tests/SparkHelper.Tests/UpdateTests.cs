using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using SparkHelper.Core.Update;
using Xunit;

namespace SparkHelper.Tests;

public class UpdateTests
{
    static ReleaseVersion V(string s) => ReleaseVersion.TryParse(s, out var v) ? v : throw new ArgumentException(s);

    [Theory]
    [InlineData("0.3.0", "0.3.0-preview.8")]          // a release is newer than its previews
    [InlineData("0.3.0-preview.10", "0.3.0-preview.9")]   // numeric parts compare as numbers
    [InlineData("0.3.0-rc.1", "0.3.0-preview.8")]
    [InlineData("0.3.1", "0.3.0")]
    [InlineData("0.10.0", "0.9.9")]
    [InlineData("1.0.0", "0.99.99")]
    [InlineData("0.3.0-preview.8.1", "0.3.0-preview.8")]
    public void Version_OrdersLikeSemVer(string newer, string older)
    {
        Assert.True(V(newer) > V(older));
        Assert.True(V(older) < V(newer));
        Assert.NotEqual(V(newer), V(older));
    }

    [Fact]
    public void Version_ParsesTagsAndBuildMetadata()
    {
        Assert.Equal(V("0.3.0"), V("v0.3.0"));
        Assert.Equal(V("0.3.0"), V("0.3.0+5ca31ca8582dcba69454577bc78102450fa9d02a"));
        Assert.Equal("0.3.0-preview.8", V("v0.3.0-preview.8+abc").ToString());
        Assert.True(V("0.3.0-preview.8").IsPrerelease);
        Assert.Equal(0, V("0.3.0").CompareTo(V("0.3.0+other")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0.3")]
    [InlineData("0.3.0.1")]
    [InlineData("a.b.c")]
    [InlineData("0.3.0-")]
    [InlineData("0.3.0-pre..1")]
    [InlineData("-1.0.0")]
    [InlineData("latest")]
    public void Version_RejectsWhatIsNotAVersion(string text) => Assert.False(ReleaseVersion.TryParse(text, out _));

    const string Zip = "SparkHelper-0.3.1-win-arm64.zip", FxZip = "SparkHelper-0.3.1-win-arm64-fx.zip";

    static string ReleaseJson(string tag = "v0.3.1", bool prerelease = false, bool draft = false, string? digest = null, long size = 1000, string? zipUrl = null) => $$"""
        {
          "tag_name": "{{tag}}", "name": "SparkHelper {{tag}}", "draft": {{(draft ? "true" : "false")}}, "prerelease": {{(prerelease ? "true" : "false")}},
          "html_url": "https://github.com/SuperDistance/SparkHelper/releases/tag/{{tag}}", "published_at": "2026-12-20T10:00:00Z",
          "body": "**New**\n\n- one\n- [two](https://example.com)",
          "assets": [
            { "name": "{{Zip}}", "size": {{size}}, "browser_download_url": "{{zipUrl ?? UpdateClient.DownloadPrefix + tag + "/" + Zip}}"{{(digest is null ? "" : $", \"digest\": \"sha256:{digest}\"")}} },
            { "name": "{{FxZip}}", "size": 500, "browser_download_url": "{{UpdateClient.DownloadPrefix}}{{tag}}/{{FxZip}}" },
            { "name": "SHA256SUMS.txt", "size": 200, "browser_download_url": "{{UpdateClient.DownloadPrefix}}{{tag}}/SHA256SUMS.txt" }
          ]
        }
        """;

    [Fact]
    public void ParseRelease_ReadsVersionNotesAndAssets()
    {
        var r = UpdateClient.ParseRelease(ReleaseJson(digest: new string('a', 64)))!;
        Assert.Equal(V("0.3.1"), r.Version);
        Assert.Equal("https://github.com/SuperDistance/SparkHelper/releases/tag/v0.3.1", r.PageUrl);
        Assert.Equal(2026, r.Published!.Value.Year);
        Assert.Equal(3, r.Assets.Count);
        Assert.Equal(new string('a', 64), r.Assets[0].Sha256);
        Assert.Null(r.Assets[1].Sha256);
        Assert.Equal(Zip, UpdateClient.PickPackage(r, selfContained: true)!.Name);
        Assert.Equal(FxZip, UpdateClient.PickPackage(r, selfContained: false)!.Name);
        Assert.Null(UpdateClient.PickPackage(r, selfContained: true, architecture: "x64"));
    }

    [Fact]
    public void ParseRelease_IgnoresDraftsPreReleasesAndGarbage()
    {
        Assert.Null(UpdateClient.ParseRelease(ReleaseJson(prerelease: true)));
        Assert.Null(UpdateClient.ParseRelease(ReleaseJson(draft: true)));
        Assert.Null(UpdateClient.ParseRelease(ReleaseJson(tag: "v0.3.1-preview.1")));
        Assert.Null(UpdateClient.ParseRelease(ReleaseJson(tag: "nightly")));
        Assert.Null(UpdateClient.ParseRelease("[]"));
        Assert.Null(UpdateClient.ParseRelease("not json"));
    }

    [Fact]
    public void PickPackage_OnlyTakesFilesFromTheProjectsReleases()
    {
        var elsewhere = UpdateClient.ParseRelease(ReleaseJson(zipUrl: "https://example.com/SuperDistance/SparkHelper/releases/download/v0.3.1/" + Zip))!;
        Assert.Null(UpdateClient.PickPackage(elsewhere, selfContained: true));
        Assert.False(UpdateClient.IsProjectDownload("http://github.com/SuperDistance/SparkHelper/releases/download/v0.3.1/x.zip"));
        Assert.False(UpdateClient.IsProjectDownload("https://github.com/SuperDistance/SparkHelper-evil/releases/download/v0.3.1/x.zip"));
        Assert.True(UpdateClient.IsProjectDownload(UpdateClient.DownloadPrefix + "v0.3.1/x.zip"));
    }

    [Fact]
    public void HashFromSums_FindsTheFilesLine()
    {
        string a = new('a', 64), b = new('B', 64);
        string sums = $"{a}  {FxZip}\n{b} *{Zip}\r\nnot a line\n";
        Assert.Equal(b.ToLowerInvariant(), UpdateClient.HashFromSums(sums, Zip));
        Assert.Equal(a, UpdateClient.HashFromSums(sums, FxZip));
        Assert.Null(UpdateClient.HashFromSums(sums, "other.zip"));
        Assert.Null(UpdateClient.HashFromSums($"{new string('z', 64)}  {Zip}", Zip));
    }

    /// <summary>Answers requests from a table of URL → (status, body), and records what was asked.</summary>
    sealed class FakeHttp(Dictionary<string, (HttpStatusCode Status, byte[] Body)> pages) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public Exception? Throw { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.ToString());
            if (Throw is not null) throw Throw;
            return Task.FromResult(pages.TryGetValue(request.RequestUri.ToString(), out var page)
                ? new HttpResponseMessage(page.Status) { Content = new ByteArrayContent(page.Body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new ByteArrayContent([]) });
        }
    }

    static FakeHttp Api(HttpStatusCode status, string body) =>
        new(new() { [UpdateClient.LatestReleaseApi] = (status, Encoding.UTF8.GetBytes(body)) });

    [Fact]
    public async Task Check_ReportsANewerRelease()
    {
        using var client = new UpdateClient(Api(HttpStatusCode.OK, ReleaseJson()));
        var check = await client.CheckAsync(V("0.3.0"));
        Assert.Equal(UpdateState.Available, check.State);
        Assert.Equal(V("0.3.1"), check.Latest!.Version);
        Assert.Null(check.Problem);
    }

    [Theory]
    [InlineData("0.3.1")]
    [InlineData("0.3.2")]
    [InlineData("0.4.0-preview.1")]   // a preview of a later version is not offered an older release
    public async Task Check_SaysUpToDateForTheSameOrANewerBuild(string installed)
    {
        using var client = new UpdateClient(Api(HttpStatusCode.OK, ReleaseJson()));
        Assert.Equal(UpdateState.UpToDate, (await client.CheckAsync(V(installed))).State);
    }

    [Fact]
    public async Task Check_OffersTheReleaseToAPreviewOfIt()
    {
        using var client = new UpdateClient(Api(HttpStatusCode.OK, ReleaseJson()));
        Assert.Equal(UpdateState.Available, (await client.CheckAsync(V("0.3.1-preview.2"))).State);
        Assert.Equal(UpdateState.Available, (await client.CheckAsync(null)).State);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Check_IsUnknownWhenGitHubDoesNotAnswerWithARelease(HttpStatusCode status)
    {
        using var client = new UpdateClient(Api(status, "{}"));
        var check = await client.CheckAsync(V("0.3.0"));
        Assert.Equal(UpdateState.Unknown, check.State);
        Assert.Null(check.Latest);
        Assert.False(string.IsNullOrWhiteSpace(check.Problem));
    }

    [Fact]
    public async Task Check_IsUnknownWithoutAConnectionOrWithAPreReleaseAnswer()
    {
        using var offline = new UpdateClient(new FakeHttp([]) { Throw = new HttpRequestException("No such host is known.") });
        var check = await offline.CheckAsync(V("0.3.0"));
        Assert.Equal(UpdateState.Unknown, check.State);
        Assert.Contains("No such host", check.Problem);
        using var pre = new UpdateClient(Api(HttpStatusCode.OK, ReleaseJson(prerelease: true)));
        Assert.Equal(UpdateState.Unknown, (await pre.CheckAsync(V("0.3.0"))).State);
    }

    static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("sparkhelper-update-test-").FullName;
        public string File(string relative, string? content = null)
        {
            string file = System.IO.Path.Combine(Path, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            if (content is not null) System.IO.File.WriteAllText(file, content);
            return file;
        }
        public void Dispose() { try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    [Fact]
    public async Task Download_SavesTheFileWhenTheHashMatches_AndUsesGitHubsDigestFirst()
    {
        byte[] data = Encoding.UTF8.GetBytes(new string('x', 5000));
        var release = UpdateClient.ParseRelease(ReleaseJson(digest: Sha(data), size: data.Length))!;
        var package = UpdateClient.PickPackage(release, selfContained: true)!;
        var http = new FakeHttp(new() { [package.Url] = (HttpStatusCode.OK, data) });
        using var client = new UpdateClient(http);
        using var temp = new TempFolder();
        string file = temp.File("down/" + Zip);
        string hash = (await client.ExpectedHashAsync(release, package))!;
        Assert.Equal(Sha(data), hash);
        Assert.Empty(http.Requests);                     // the digest came with the release: no SHA256SUMS.txt request
        var seen = new List<long>();
        await client.DownloadAsync(package, hash, file, new SyncProgress(p => seen.Add(p.Done)));
        Assert.Equal(data, File.ReadAllBytes(file));
        Assert.Equal(data.Length, seen[^1]);
    }

    sealed class SyncProgress(Action<(long Done, long Total)> report) : IProgress<(long Done, long Total)>
    {
        public void Report((long Done, long Total) value) => report(value);
    }

    [Fact]
    public async Task ExpectedHash_FallsBackToSha256Sums()
    {
        var release = UpdateClient.ParseRelease(ReleaseJson())!;
        var package = UpdateClient.PickPackage(release, selfContained: true)!;
        string sums = $"{new string('c', 64)}  {Zip}\n";
        using var client = new UpdateClient(new FakeHttp(new() { [UpdateClient.DownloadPrefix + "v0.3.1/SHA256SUMS.txt"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(sums)) }));
        Assert.Equal(new string('c', 64), await client.ExpectedHashAsync(release, package));
        var other = UpdateClient.PickPackage(release, selfContained: false)!;
        Assert.Null(await client.ExpectedHashAsync(release, other));   // no line for that file
    }

    [Fact]
    public async Task Download_RefusesAWrongHashSizeOrHost_AndLeavesNoFile()
    {
        byte[] data = Encoding.UTF8.GetBytes(new string('x', 5000));
        using var temp = new TempFolder();
        string file = temp.File("down/" + Zip);

        var release = UpdateClient.ParseRelease(ReleaseJson(size: data.Length))!;
        var package = UpdateClient.PickPackage(release, selfContained: true)!;
        using var client = new UpdateClient(new FakeHttp(new() { [package.Url] = (HttpStatusCode.OK, data) }));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.DownloadAsync(package, new string('0', 64), file));
        Assert.False(File.Exists(file));

        // The release says 100 bytes, the server sends 5000.
        await Assert.ThrowsAsync<InvalidDataException>(() => client.DownloadAsync(package with { Size = 100 }, Sha(data), file));
        Assert.False(File.Exists(file));
        // ... or fewer than it says.
        await Assert.ThrowsAsync<InvalidDataException>(() => client.DownloadAsync(package with { Size = 6000 }, Sha(data), file));
        Assert.False(File.Exists(file));

        await Assert.ThrowsAsync<InvalidDataException>(() => client.DownloadAsync(package with { Url = "https://example.com/x.zip" }, Sha(data), file));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.DownloadAsync(package with { Size = UpdateClient.MaxDownloadBytes + 1 }, Sha(data), file));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.DownloadAsync(package with { Url = UpdateClient.DownloadPrefix + "v0.3.1/missing.zip" }, Sha(data), file));
        Assert.False(File.Exists(file));
    }

    static string MakeZip(TempFolder temp, params (string Name, string Content)[] entries)
    {
        string zip = temp.File("release.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(content);
        }
        return zip;
    }

    [Fact]
    public void Install_ReplacesFilesIncludingOnesInUse_AndCleanUpRemovesWhatWasMovedAside()
    {
        using var temp = new TempFolder();
        string app = Path.Combine(temp.Path, "app"), work = Path.Combine(temp.Path, "work"), staging = Path.Combine(work, "unpacked");
        temp.File("app/SparkHelper.exe", "old app");
        temp.File("app/spark.exe", "old cli");
        temp.File("app/docs/CLI.md", "old doc");
        temp.File("app/mine.old", "the user's own file");
        temp.File("app/notes.txt", "kept");
        string zip = MakeZip(temp, ("SparkHelper.exe", "new app"), ("spark.exe", "new cli"), ("docs/CLI.md", "new doc"), ("docs/NEW.md", "added"));

        // A running executable can be renamed but not overwritten or deleted: hold it open the way Windows does.
        using (new FileStream(Path.Combine(app, "SparkHelper.exe"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            UpdateInstaller.Unpack(zip, staging);
            var moved = UpdateInstaller.Apply(staging, app);
            UpdateInstaller.WriteManifest(moved, work);
            Assert.Equal(3, moved.Count);
        }
        Assert.Equal("new app", File.ReadAllText(Path.Combine(app, "SparkHelper.exe")));
        Assert.Equal("new cli", File.ReadAllText(Path.Combine(app, "spark.exe")));
        Assert.Equal("new doc", File.ReadAllText(Path.Combine(app, "docs", "CLI.md")));
        Assert.Equal("added", File.ReadAllText(Path.Combine(app, "docs", "NEW.md")));
        Assert.Equal("old app", File.ReadAllText(Path.Combine(app, "SparkHelper.exe.old")));

        UpdateInstaller.CleanUp(app, work);
        Assert.False(File.Exists(Path.Combine(app, "SparkHelper.exe.old")));
        Assert.False(File.Exists(Path.Combine(app, "docs", "CLI.md.old")));
        Assert.False(Directory.Exists(work));
        Assert.True(File.Exists(Path.Combine(app, "mine.old")));       // not one of ours
        Assert.Equal("kept", File.ReadAllText(Path.Combine(app, "notes.txt")));
        UpdateInstaller.CleanUp(app, work);                            // nothing left to do: no error
    }

    [Fact]
    public void Install_PutsEverythingBackWhenAFileCannotBePlaced()
    {
        using var temp = new TempFolder();
        string app = Path.Combine(temp.Path, "app"), staging = Path.Combine(temp.Path, "work", "unpacked");
        temp.File("app/SparkHelper.exe", "old app");
        temp.File("app/spark.exe", "old cli");
        temp.File("app/zz-locked.txt", "locked");
        string zip = MakeZip(temp, ("SparkHelper.exe", "new app"), ("spark.exe", "new cli"), ("zz-locked.txt", "new"));
        UpdateInstaller.Unpack(zip, staging);
        // Opened without delete sharing: this file can be neither renamed nor replaced.
        using (new FileStream(Path.Combine(app, "zz-locked.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => UpdateInstaller.Apply(staging, app));
        Assert.Equal("old app", File.ReadAllText(Path.Combine(app, "SparkHelper.exe")));
        Assert.Equal("old cli", File.ReadAllText(Path.Combine(app, "spark.exe")));
        Assert.Equal("locked", File.ReadAllText(Path.Combine(app, "zz-locked.txt")));
        Assert.Empty(Directory.GetFiles(app, "*.old"));
    }

    [Fact]
    public void Unpack_RefusesAnArchiveThatIsNotARelease_AndCleanUpIgnoresFilesOutsideTheApp()
    {
        using var temp = new TempFolder();
        string staging = Path.Combine(temp.Path, "work", "unpacked");
        Assert.Throws<InvalidDataException>(() => UpdateInstaller.Unpack(MakeZip(temp, ("SparkHelper.exe", "x"), ("readme.txt", "y")), staging));

        string app = Path.Combine(temp.Path, "app"), work = Path.Combine(temp.Path, "work2");
        Directory.CreateDirectory(app);
        string outside = temp.File("elsewhere/important.old", "keep"), notOld = temp.File("app/keep.txt", "keep");
        UpdateInstaller.WriteManifest([outside, notOld, Path.Combine(app, "..", "elsewhere", "important.old")], work);
        UpdateInstaller.CleanUp(app, work);
        Assert.True(File.Exists(outside));
        Assert.True(File.Exists(notOld));
        Assert.True(UpdateInstaller.CanWrite(app));
        Assert.False(UpdateInstaller.CanWrite(Path.Combine(temp.Path, "missing")));
    }

    [Theory]
    [InlineData("https://github.com/SuperDistance/SparkHelper/releases/tag/v0.3.4")]
    [InlineData("https://github.com/superdistance/sparkhelper/releases/tag/v0.3.4")]   // GitHub ignores case here
    [InlineData("https://GitHub.com/SuperDistance/SparkHelper/releases/tag/v0.4.0-preview.1")]
    public void ReleasePage_OpensThisProjectsReleasePages(string url) =>
        Assert.Equal(new Uri(url).AbsoluteUri, UpdateClient.ReleasePageOrList(url));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("https://github.com/SuperDistance/SparkHelperX/releases/tag/v9.9.9")]       // look-alike repository
    [InlineData("https://github.com/SuperDistance/SparkHelper-evil/releases/tag/v9.9.9")]
    [InlineData("https://github.com/SuperDistance/SparkHelper")]                            // not a release page
    [InlineData("https://github.com/SuperDistance/SparkHelper/releases/")]
    [InlineData("https://github.com/SuperDistance/SparkHelper/issues/1")]
    [InlineData("https://github.com/SuperDistance/SparkHelper/releases/../../Other/repo")]  // dot segments leave the project
    [InlineData("https://github.com/SuperDistance/SparkHelper/releases/tag/%2e%2e")]
    [InlineData("http://github.com/SuperDistance/SparkHelper/releases/tag/v0.3.4")]         // not https
    [InlineData("https://github.com.evil.example/SuperDistance/SparkHelper/releases/tag/v1")]
    [InlineData("https://evil.example@github.com/SuperDistance/SparkHelper/releases/tag/v1")]
    [InlineData("https://github.com:8443/SuperDistance/SparkHelper/releases/tag/v1")]
    [InlineData("https://github.com/SuperDistance/SparkHelper/releases/tag/v1?next=https://evil.example")]
    [InlineData("file:///C:/SuperDistance/SparkHelper/releases/tag/v1")]
    public void ReleasePage_FallsBackToTheReleaseList(string? url) =>
        Assert.Equal(UpdateClient.ReleasesUrl, UpdateClient.ReleasePageOrList(url));
}
