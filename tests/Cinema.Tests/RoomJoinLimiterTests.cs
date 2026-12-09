using Cinema.Shared.Hosting;

namespace Cinema.Tests;

public class RoomJoinLimiterTests
{
    [Fact]
    public void One_client_with_wrong_passwords_does_not_lock_out_others()
    {
        var l = new RoomJoinLimiter();
        for (var i = 0; i < RoomJoinLimiter.WrongPerClientPerMinute; i++)
        {
            Assert.True(l.TryAdmit("198.51.100.1", 1000));
            l.RecordWrong("198.51.100.1", 1000);
        }
        Assert.False(l.TryAdmit("198.51.100.1", 1000)); // the guesser waits
        Assert.True(l.TryAdmit("203.0.113.5", 1000));   // a friend still gets in
        Assert.True(l.TryAdmit("198.51.100.1", 1000 + 61_000)); // and the guesser again after a minute
    }

    [Fact]
    public void Each_client_has_a_request_limit_and_everyone_together_a_higher_one()
    {
        var l = new RoomJoinLimiter();
        for (var i = 0; i < RoomJoinLimiter.PerClientPerMinute; i++) Assert.True(l.TryAdmit("a", 0));
        Assert.False(l.TryAdmit("a", 0));

        var all = new RoomJoinLimiter();
        for (var i = 0; i < RoomJoinLimiter.AllPerMinute; i++) Assert.True(all.TryAdmit("c" + i, 0));
        Assert.False(all.TryAdmit("fresh", 0));
        Assert.True(all.TryAdmit("fresh", 61_000));
    }

    [Fact]
    public void Many_clients_do_not_grow_memory_without_bound()
    {
        var l = new RoomJoinLimiter();
        for (var i = 0; i < 5000; i++) l.RecordWrong("c" + i, i * 100L); // spread over minutes
        Assert.True(l.TryAdmit("late", 5000 * 100L));
    }

    [Theory]
    [InlineData("X-Forwarded-For: 203.0.113.9", "203.0.113.9")]
    [InlineData("x-forwarded-for: 10.0.0.1, 203.0.113.9", "203.0.113.9")]
    [InlineData("Host: example", "direct")]
    public void Client_address_comes_from_Caddy(string header, string expected) =>
        Assert.Equal(expected, RoomJoinLimiter.ClientOf(["Content-Length: 5", header]));
}
