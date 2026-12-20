using Cinema.Shared.Live;

namespace Cinema.Tests;

/// <summary>A100: chat codes can't spam the prompt or interrupt combat and duties.</summary>
public class ChatOfferGateTests
{
    private static readonly DateTime T0 = new(2026, 12, 20, 20, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Same_sender_is_quiet_for_30_seconds()
    {
        var g = new ChatOfferGate<string>();
        Assert.True(g.ShouldOffer("A", "c1", T0));
        Assert.False(g.ShouldOffer("A", "c2", T0.AddSeconds(29)));
        Assert.True(g.ShouldOffer("A", "c3", T0.AddSeconds(30)));
        Assert.True(g.ShouldOffer("B", "c4", T0.AddSeconds(1)));
    }

    [Fact]
    public void Dismissing_restarts_the_quiet_time()
    {
        var g = new ChatOfferGate<string>();
        g.ShouldOffer("A", "c1", T0);
        g.Dismissed("A", T0.AddSeconds(25));
        Assert.False(g.ShouldOffer("A", "c2", T0.AddSeconds(40)));
        Assert.True(g.ShouldOffer("A", "c2", T0.AddSeconds(56)));
    }

    [Fact]
    public void Alternating_codes_do_not_reopen_the_prompt()
    {
        var g = new ChatOfferGate<string>();
        Assert.True(g.ShouldOffer("A", "x", T0));
        Assert.True(g.ShouldOffer("B", "y", T0));
        for (var i = 1; i < 10; i++)
        {
            Assert.False(g.ShouldOffer("A", "x", T0.AddMinutes(i)));
            Assert.False(g.ShouldOffer("B", "y", T0.AddMinutes(i)));
        }
    }

    [Fact]
    public void Only_the_last_ten_codes_are_remembered()
    {
        var g = new ChatOfferGate<string>();
        for (var i = 0; i < 11; i++) Assert.True(g.ShouldOffer("S" + i, "code" + i, T0));
        Assert.True(g.ShouldOffer("Z", "code0", T0)); // pushed out by ten newer codes
        Assert.False(g.ShouldOffer("Y", "code10", T0));
    }

    [Fact]
    public void While_busy_only_the_newest_offer_is_kept_and_shown_after()
    {
        var g = new ChatOfferGate<string>();
        g.Hold("first");
        g.Hold("second");
        Assert.Null(g.TakeWhenFree(busy: true));
        Assert.True(g.HasHeld);
        Assert.Equal("second", g.TakeWhenFree(busy: false));
        Assert.Null(g.TakeWhenFree(busy: false));
    }

    [Fact]
    public void Sender_names_compare_without_case() 
    {
        var g = new ChatOfferGate<string>();
        g.ShouldOffer("Mira Starfall", "c1", T0);
        Assert.False(g.ShouldOffer("mira starfall", "c2", T0.AddSeconds(5)));
    }
}
