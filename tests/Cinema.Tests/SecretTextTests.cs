using System.Security.Cryptography;
using Cinema.Shared.Settings;

namespace Cinema.Tests;

/// <summary>A98: own-server keys are stored encrypted; plain text stays in memory.</summary>
public class SecretTextTests
{
    // A reversible stand-in for DPAPI; "another PC" uses a different mask.
    private static Func<byte[], byte[]> Mask(byte m) => b => b.Select(x => (byte)(x ^ m)).Prepend(m).ToArray();
    private static Func<byte[], byte[]> Unmask(byte m) => b => b.Length > 0 && b[0] == m ? b.Skip(1).Select(x => (byte)(x ^ m)).ToArray() : throw new CryptographicException("wrong key");

    private static SecretText On(byte pc) => new(Mask(pc), Unmask(pc));

    [Fact]
    public void Stored_value_is_not_the_plain_text_and_round_trips()
    {
        var a = On(0x5A);
        a.Plain = "s3cret";
        var disk = a.Stored;
        Assert.DoesNotContain("s3cret", disk);
        var b = On(0x5A);
        Assert.False(b.Load(null, disk));
        Assert.Equal("s3cret", b.Plain);
        Assert.False(b.Unreadable);
    }

    [Fact]
    public void Old_plain_text_is_migrated()
    {
        var a = On(1);
        Assert.True(a.Load("legacy", ""));
        Assert.Equal("legacy", a.Plain);
        Assert.NotEqual("", a.Stored);
    }

    [Fact]
    public void Another_pc_cannot_read_it_and_keeps_it_until_replaced()
    {
        var mine = On(1);
        mine.Plain = "key";
        var disk = mine.Stored;
        var other = On(2);
        Assert.False(other.Load(null, disk));
        Assert.True(other.Unreadable);
        Assert.Equal("", other.Plain);
        Assert.Equal(disk, other.Stored);
        other.Plain = "new";
        Assert.NotEqual(disk, other.Stored);
        other.Clear();
        Assert.Equal("", other.Stored);
        Assert.False(other.Unreadable);
    }

    [Fact]
    public void Garbage_counts_as_unreadable()
    {
        var a = On(1);
        a.Load(null, "not base64!!");
        Assert.True(a.Unreadable);
    }

    [Fact]
    public void Empty_stays_empty()
    {
        var a = On(1);
        Assert.False(a.Load(null, null));
        Assert.Equal("", a.Stored);
    }
}
