using System.Numerics;
using Cinema.Shared.Screens;

namespace Cinema.Tests;

public class ScreenCodeTests
{
    private static readonly GameLocation House = new(1250, 74, true, 0, 11, 23, 0);

    private static ScreenPlacement Screen(string name, float x, float yaw, float width) =>
        new(Guid.NewGuid(), name, new Vector3(x, 1.75f, -12.5f), yaw, -5.5f, 0, width, true);

    [Fact]
    public void Round_trip_keeps_place_positions_angles_and_sizes()
    {
        var code = ScreenCode.Create(House, [Screen("Main", 3.25f, 90.25f, 5f), Screen("Bar TV", -7.5f, -179.99f, 1.5f) with { Visible = false }]);
        Assert.StartsWith(ScreenCode.Prefix, code);
        Assert.True(ScreenCode.FitsInChat(code));
        Assert.True(ScreenCode.TryParse("look: " + code + " !", out var info, out var problem), problem);
        Assert.Equal(House.Key, info!.Location.Key);
        Assert.Equal(2, info.Screens.Count);
        var a = info.Screens[0];
        Assert.Equal(("Main", 3.25f, 1.75f, -12.5f), (a.Name, a.Position.X, a.Position.Y, a.Position.Z));
        Assert.Equal(90.25f, a.Yaw, 2);
        Assert.Equal(-5.5f, a.Pitch, 2);
        Assert.Equal(5f, a.Width, 3);
        Assert.False(info.Screens[1].Visible);
        Assert.Equal(-179.99f, info.Screens[1].Yaw, 2);
    }

    [Fact]
    public void Shared_screens_get_new_ids()
    {
        var s = Screen("Main", 0, 0, 3);
        ScreenCode.TryParse(ScreenCode.Create(House, [s]), out var info, out _);
        Assert.NotEqual(s.Id, info!.Screens[0].Id);
    }

    [Fact]
    public void Zone_codes_work_too()
    {
        var zone = new GameLocation(132, 74, false, 0, 0, 0, 0);
        ScreenCode.TryParse(ScreenCode.Create(zone, [Screen("Plaza", 1, 0, 9)]), out var info, out _);
        Assert.Equal("zone:t132", info!.Location.Key);
    }

    [Fact]
    public void Eight_screens_still_fit_in_chat()
    {
        var many = Enumerable.Range(0, ScreenLimits.MaxScreensPerLocation).Select(i => Screen("Screen " + i, i, i, 3)).ToList();
        Assert.True(ScreenCode.FitsInChat(ScreenCode.Create(House, many)));
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("cinema-screens:")]
    [InlineData("cinema-screens:AAAA")]
    [InlineData("cinema-screens:!!!!")]
    public void Junk_is_refused(string text) => Assert.False(ScreenCode.TryParse(text, out _, out _));

    [Fact]
    public void Truncated_or_extended_codes_are_refused()
    {
        var code = ScreenCode.Create(House, [Screen("Main", 0, 0, 3)]);
        Assert.False(ScreenCode.TryParse(code[..^4], out _, out _));
        var bytes = Cinema.Shared.Live.InviteCode.FromBase64Url(code[ScreenCode.Prefix.Length..]).Concat(new byte[] { 0 }).ToArray();
        Assert.False(ScreenCode.TryParse(ScreenCode.Prefix + Cinema.Shared.Live.DevToken.Base64Url(bytes), out _, out _));
    }

    [Fact]
    public void Hostile_values_are_cleaned()
    {
        // A hand-made code: control characters in the name, a NaN position.
        var good = ScreenCode.Create(House, [Screen("Main\u0007", 0, 0, 3)]);
        Assert.True(ScreenCode.TryParse(good, out var info, out _));
        Assert.Equal("Main", info!.Screens[0].Name);
        var bytes = Cinema.Shared.Live.InviteCode.FromBase64Url(good[ScreenCode.Prefix.Length..]);
        var nameLen = bytes[15];
        BitConverter.GetBytes(float.NaN).CopyTo(bytes, 16 + nameLen);
        Assert.False(ScreenCode.TryParse(ScreenCode.Prefix + Cinema.Shared.Live.DevToken.Base64Url(bytes), out _, out _));
    }

    [Fact]
    public void Replacing_all_screens_is_one_undo_step()
    {
        var layout = new ScreenLayout(House.Key, [Screen("Mine", 0, 0, 3)]);
        layout.ReplaceAll([Screen("Theirs", 1, 0, 5), Screen("Theirs 2", 2, 0, 5)]);
        Assert.Equal(2, layout.Screens.Count);
        layout.Undo();
        Assert.Equal("Mine", Assert.Single(layout.Screens).Name);
    }
}
