using DownScaler24K.Core.Updates;

namespace DownScaler24K.Core.Tests;

/// <summary>Reading GitHub's release answer and comparing versions (the update check).</summary>
public sealed class ReleasesTests
{
    [Theory]
    [InlineData("v0.4.0", "0.4.0")]
    [InlineData("V1.2", "1.2.0")]
    [InlineData("1.2.1", "1.2.1")]          // the tags of this repository have no "v"
    [InlineData("V 1.1", "1.1.0")]
    [InlineData("1.10.3-beta.1", "1.10.3")]
    [InlineData("v2.0.0+build5", "2.0.0")]
    public void Tags_with_a_version_are_read(string tag, string expected) =>
        Assert.Equal(Version.Parse(expected), Releases.ParseTag(tag));

    [Theory]
    [InlineData("release")]
    [InlineData("release-1")]
    [InlineData("7")]
    [InlineData("")]
    [InlineData(null)]
    public void Tags_without_a_version_are_ignored(string? tag) => Assert.Null(Releases.ParseTag(tag));

    [Fact]
    public void Only_a_strictly_newer_version_is_an_update()
    {
        Assert.True(Releases.IsNewer(new Version(0, 5, 0), new Version(0, 4, 0, 0)));
        Assert.True(Releases.IsNewer(new Version(0, 10, 0), new Version(0, 9, 9)));
        Assert.True(Releases.IsNewer(new Version(1, 3, 1), new Version(1, 3, 0, 0)));
        Assert.False(Releases.IsNewer(new Version(0, 4, 0), new Version(0, 4, 0, 7)));   // the fourth number does not count
        Assert.False(Releases.IsNewer(new Version(1, 2, 1), new Version(1, 3, 0)));      // never a downgrade
        Assert.False(Releases.IsNewer(new Version(1, 3), new Version(1, 3, 0)));
    }

    private const string Sample = """
        {
          "tag_name": "v1.3.1", "draft": false, "prerelease": false,
          "html_url": "https://github.com/dashibo/MSFS2024-Downscaler/releases/tag/v1.3.1",
          "body": "Fixes",
          "assets": [
            { "name": "DownScaler24K-Setup-1.3.1.exe", "size": 5, "browser_download_url": "https://example.invalid/setup" },
            { "name": "DownScaler24K.exe", "size": 62000000, "browser_download_url": "https://github.com/dashibo/MSFS2024-Downscaler/releases/download/v1.3.1/DownScaler24K.exe" },
            { "name": "DownScaler24K.exe.sha256", "size": 84, "browser_download_url": "https://github.com/dashibo/MSFS2024-Downscaler/releases/download/v1.3.1/DownScaler24K.exe.sha256" }
          ]
        }
        """;

    [Fact]
    public void A_release_answer_gives_version_page_and_both_files()
    {
        var r = Releases.Parse(Sample)!;
        Assert.Equal(new Version(1, 3, 1), r.Version);
        Assert.Equal("v1.3.1", r.Tag);
        Assert.Equal("Fixes", r.Notes);
        Assert.EndsWith("/DownScaler24K.exe", r.ExeUrl);
        Assert.EndsWith("/DownScaler24K.exe.sha256", r.ShaUrl);
        Assert.Equal(62000000, r.ExeSize);
        Assert.True(Releases.IsGitHubPage(r.PageUrl));
    }

    [Theory]
    [InlineData("""{ "tag_name": "v9.0.0", "draft": true, "prerelease": false, "assets": [] }""")]
    [InlineData("""{ "tag_name": "v9.0.0", "draft": false, "prerelease": true, "assets": [] }""")]
    [InlineData("""{ "tag_name": "release", "draft": false, "prerelease": false, "assets": [] }""")]
    [InlineData("""{ "message": "Not Found" }""")]
    [InlineData("[]")]
    public void Drafts_pre_releases_and_other_answers_are_no_release(string json) => Assert.Null(Releases.Parse(json));

    [Fact]
    public void A_release_without_the_files_is_read_but_has_nothing_to_install()
    {
        // The release 1.2.1 of this repository only has a zip.
        var r = Releases.Parse("""{ "tag_name": "1.2.1", "html_url": "https://github.com/x/y/releases/tag/1.2.1", "assets": [ { "name": "DownScaler24K-v1.2.1.zip", "browser_download_url": "https://github.com/x" } ] }""")!;
        Assert.Equal(new Version(1, 2, 1), r.Version);
        Assert.Null(r.ExeUrl);
        Assert.Null(r.ShaUrl);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  DownScaler24K.exe")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF\r\n")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef *DownScaler24K.exe")]
    public void Checksum_files_in_the_usual_forms_are_read(string text) =>
        Assert.Equal("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", Releases.ParseChecksum(text));

    [Theory]
    [InlineData("")]
    [InlineData("not a hash")]
    [InlineData("0123456789abcdef")]                                                              // too short
    [InlineData("zz23456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  DownScaler24K.exe")]
    public void Anything_else_is_no_checksum(string text) => Assert.Null(Releases.ParseChecksum(text));

    [Theory]
    [InlineData("https://github.com/dashibo/MSFS2024-Downscaler/releases/tag/v1.3.1", true)]
    [InlineData("http://github.com/dashibo/x", false)]             // not https
    [InlineData("https://github.com.evil.example/x", false)]
    [InlineData("https://evil.example/github.com", false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("", false)]
    public void Only_https_pages_on_github_are_opened(string url, bool ok) => Assert.Equal(ok, Releases.IsGitHubPage(url));
}
