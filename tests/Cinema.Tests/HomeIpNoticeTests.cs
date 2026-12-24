using Cinema.Shared.Live;

namespace Cinema.Tests;

public class HomeIpNoticeTests
{
    private const string Home = "wss://203.0.113.7";
    private static readonly string Password = RoomCode.NewPassword();

    [Fact]
    public void FirstTimeNotice_waits_then_never_asks_again()
    {
        var saved = false;
        var ran = 0;
        var notice = new FirstTimeNotice(() => saved, () => saved = true);

        notice.Before(() => ran++);
        Assert.Equal(0, ran);
        Assert.True(notice.TakeOpenRequest());
        Assert.False(notice.TakeOpenRequest());
        notice.Understood();
        Assert.True(saved);
        Assert.Equal(1, ran);
        notice.Understood(); // a second click does nothing
        Assert.Equal(1, ran);

        notice.Before(() => ran++);
        Assert.Equal(2, ran);
        Assert.False(notice.TakeOpenRequest());
    }

    [Fact]
    public void FirstTimeNotice_cancel_drops_the_action_and_asks_again()
    {
        var saved = false;
        var ran = 0;
        var notice = new FirstTimeNotice(() => saved, () => saved = true);
        notice.Before(() => ran++);
        notice.TakeOpenRequest();
        notice.Cancel();
        notice.Understood();
        Assert.False(saved);
        Assert.Equal(0, ran);
        notice.Before(() => ran++);
        Assert.True(notice.TakeOpenRequest());
    }

    [Fact]
    public void FirstTimeNotice_keeps_only_the_newest_action()
    {
        var saved = false;
        var ran = "";
        var notice = new FirstTimeNotice(() => saved, () => saved = true);
        notice.Before(() => ran += "a");
        notice.Before(() => ran += "b");
        notice.Understood();
        Assert.Equal("b", ran);
    }

    [Fact]
    public void Own_code_with_the_home_address_is_detected()
    {
        var code = RoomCode.Create(Home, "movies", Password);
        Assert.True(HomeIpNotice.IsOwnHomeCode(code, Password, null, Home));
        Assert.True(HomeIpNotice.IsOwnHomeCode(code, Password, Home, ""));
        Assert.True(HomeIpNotice.IsOwnHomeCode(code, Password, " WSS://203.0.113.7/ "));
        Assert.True(HomeIpNotice.IsOwnHomeCode(RoomCode.Find("join me: " + code + " !"), Password, Home));
    }

    [Fact]
    public void Other_codes_are_not_the_home_code()
    {
        var rented = RoomCode.Create("wss://video.example.com", "movies", Password);
        Assert.False(HomeIpNotice.IsOwnHomeCode(rented, Password, null, Home)); // own room on a rented server
        var someone = RoomCode.Create(Home, "movies", RoomCode.NewPassword());
        Assert.False(HomeIpNotice.IsOwnHomeCode(someone, Password, Home)); // someone else's, or an old code
        var own = RoomCode.Create(Home, "movies", Password);
        Assert.False(HomeIpNotice.IsOwnHomeCode(own, "", Home));
        Assert.False(HomeIpNotice.IsOwnHomeCode(own, Password));
        Assert.False(HomeIpNotice.IsOwnHomeCode(own, Password, null, "", " "));
        Assert.False(HomeIpNotice.IsOwnHomeCode(null, Password, Home));
        Assert.False(HomeIpNotice.IsOwnHomeCode(own[..^4], Password, Home)); // cut off in chat
    }

    [Fact]
    public void Each_code_is_mentioned_once()
    {
        var shown = new List<string>();
        var first = RoomCode.Create(Home, "movies", Password);
        var second = RoomCode.Create(Home, "movies", RoomCode.NewPassword());
        Assert.False(HomeIpNotice.WasShown(shown, first));
        Assert.True(HomeIpNotice.MarkShown(shown, first));
        Assert.False(HomeIpNotice.MarkShown(shown, first));
        Assert.True(HomeIpNotice.WasShown(shown, first));
        Assert.True(HomeIpNotice.MarkShown(shown, second));
        Assert.True(HomeIpNotice.WasShown(shown, first));
        Assert.DoesNotContain(shown, s => first.Contains(s) || s.Contains(Password));
    }

    [Fact]
    public void Only_the_newest_codes_are_remembered()
    {
        var shown = new List<string>();
        for (var i = 0; i < 15; i++) HomeIpNotice.MarkShown(shown, "code" + i);
        Assert.Equal(HomeIpNotice.RememberedCodes, shown.Count);
        Assert.False(HomeIpNotice.WasShown(shown, "code4"));
        Assert.True(HomeIpNotice.WasShown(shown, "code5"));
        Assert.True(HomeIpNotice.WasShown(shown, "code14"));
    }
}
