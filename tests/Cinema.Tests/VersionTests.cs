using Cinema.Shared.About;

namespace Cinema.Tests;

/// <summary>A99: one version (Directory.Build.props) for every project, matching the newest changelog section.</summary>
public class VersionTests
{
    [Fact]
    public void Newest_released_changelog_section_matches_the_build_version()
    {
        var built = ReleaseNotes.Normalize(typeof(ReleaseNotes).Assembly.GetName().Version!);
        var newest = ReleaseNotes.LoadEmbedded()[0].Version;
        Assert.Equal(ReleaseNotes.Normalize(newest), built);
    }

    [Fact]
    public void Tests_and_shared_library_share_the_version() =>
        Assert.Equal(typeof(ReleaseNotes).Assembly.GetName().Version, typeof(VersionTests).Assembly.GetName().Version);
}
