using Cinema.Shared.Hosting;

namespace Cinema.Tests;

/// <summary>A96: install markers record the extracted program's hash; old markers mean "set up again".</summary>
public class InstallMarkerTests
{
    private static readonly string ExeHash = new('a', 64);

    [Fact]
    public void Marker_round_trips() =>
        Assert.Equal(ExeHash, HostPlan.ParseInstallMarker(HostPlan.Caddy, HostPlan.InstallMarker(HostPlan.Caddy, ExeHash.ToUpperInvariant())));

    [Fact]
    public void Old_zip_only_markers_count_as_not_installed() =>
        Assert.Null(HostPlan.ParseInstallMarker(HostPlan.Caddy, HostPlan.Caddy.Sha256));

    [Fact]
    public void A_marker_for_another_download_counts_as_not_installed() =>
        Assert.Null(HostPlan.ParseInstallMarker(HostPlan.LiveKit, HostPlan.InstallMarker(HostPlan.Caddy, ExeHash)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("zip x\nexe y")]
    public void Broken_markers_count_as_not_installed(string? text) =>
        Assert.Null(HostPlan.ParseInstallMarker(HostPlan.Caddy, text));

    [Fact]
    public void Windows_line_endings_are_accepted() =>
        Assert.Equal(ExeHash, HostPlan.ParseInstallMarker(HostPlan.Caddy, HostPlan.InstallMarker(HostPlan.Caddy, ExeHash).Replace("\n", "\r\n")));

    [Fact]
    public void Old_markers_are_recognised_for_the_one_time_update()
    {
        Assert.True(HostPlan.IsOldInstallMarker(HostPlan.Caddy, HostPlan.Caddy.Sha256 + "\r\n"));
        Assert.True(HostPlan.IsOldInstallMarker(HostPlan.Caddy, HostPlan.Caddy.Sha256.ToUpperInvariant()));
        Assert.False(HostPlan.IsOldInstallMarker(HostPlan.Caddy, HostPlan.InstallMarker(HostPlan.Caddy, new string('a', 64))));
        Assert.False(HostPlan.IsOldInstallMarker(HostPlan.LiveKit, HostPlan.Caddy.Sha256));
        Assert.False(HostPlan.IsOldInstallMarker(HostPlan.Caddy, null));
    }
}
