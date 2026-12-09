using System.Runtime.Versioning;
using Cinema.Shared.Ipc;

namespace Cinema.Tests;

[SupportedOSPlatform("windows")]
public unsafe class FrameMemoryTests
{
    private static byte[] Picture(int width, int height, byte fill) => Enumerable.Repeat(fill, width * height * 4).ToArray();

    [Fact]
    public void Picture_written_by_one_side_is_read_by_the_other()
    {
        using var writer = FrameMemory.Create(8, 4);
        Assert.True(IpcValidator.IsTextureName(writer.Name));
        using var reader = FrameMemory.Open(writer.Name, 8, 4);
        Assert.Equal(0, reader.Sequence);

        writer.Write(Picture(8, 4, 0x5A));
        byte[]? got = null;
        var seq = reader.TryCopy(0, p => got = new ReadOnlySpan<byte>((void*)p, 8 * 4 * 4).ToArray());
        Assert.Equal(2, seq);
        Assert.All(got!, b => Assert.Equal(0x5A, b));

        // Nothing new: no copy.
        var copies = 0;
        Assert.Equal(2, reader.TryCopy(2, _ => copies++));
        Assert.Equal(0, copies);

        writer.Write(Picture(8, 4, 0x11));
        Assert.Equal(4, reader.TryCopy(2, _ => copies++));
        Assert.Equal(1, copies);
    }

    [Fact]
    public void A_picture_overwritten_during_the_copy_is_not_kept()
    {
        using var writer = FrameMemory.Create(4, 4);
        using var reader = FrameMemory.Open(writer.Name, 4, 4);
        writer.Write(Picture(4, 4, 1));
        // The companion writes the next picture while the plugin is copying.
        Assert.Equal(0, reader.TryCopy(0, _ => writer.Write(Picture(4, 4, 2))));
        Assert.Equal(4, reader.TryCopy(0, _ => { }));
    }

    [Fact]
    public void Opening_with_the_wrong_size_or_name_fails()
    {
        using var writer = FrameMemory.Create(4, 4);
        Assert.Throws<InvalidDataException>(() => FrameMemory.Open(writer.Name, 8, 2));
        Assert.Throws<FileNotFoundException>(() => FrameMemory.Open("CinemaCapture_MDOESNOTEXIST", 4, 4));
    }

    [Fact]
    public void Rows_with_padding_are_packed()
    {
        using var writer = FrameMemory.Create(2, 2);
        using var reader = FrameMemory.Open(writer.Name, 2, 2);
        // Two rows of 8 bytes, each followed by 8 bytes of padding (a mapped GPU texture's RowPitch).
        var src = new byte[32];
        for (var i = 0; i < 8; i++) { src[i] = 1; src[16 + i] = 2; src[8 + i] = 9; src[24 + i] = 9; }
        fixed (byte* p = src) writer.Write((nint)p, 16);
        byte[]? got = null;
        reader.TryCopy(0, p => got = new ReadOnlySpan<byte>((void*)p, 16).ToArray());
        Assert.Equal([1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2], got);
        Assert.Throws<ArgumentException>(() => writer.Write(1, 4)); // pitch shorter than a row
    }

    [Fact]
    public void Too_small_a_picture_is_refused()
    {
        using var writer = FrameMemory.Create(4, 4);
        Assert.Throws<ArgumentException>(() => writer.Write(new byte[10]));
    }

    [Fact]
    public void Memory_names_are_validated_like_texture_names()
    {
        Assert.Null(IpcValidator.Validate(new WatchSurface(1, "CinemaCapture_MAB", 640, 360, 1, 0, "CinemaCapture_MAB")));
        Assert.Equal("memoryName", IpcValidator.Validate(new WatchSurface(1, "CinemaCapture_MAB", 640, 360, 1, 0, @"Global\evil")));
        Assert.Equal("watchId", IpcValidator.Validate(new UseFrameMemory(0)));
        Assert.Equal("sessionId", IpcValidator.Validate(new UseCaptureFrameMemory(0)));
        Assert.Null(IpcValidator.Validate(new CaptureSurface(3, "monitor:X", "CinemaCapture_MAB", 640, 360, 1, 0, "CinemaCapture_MAB")));
    }
}
