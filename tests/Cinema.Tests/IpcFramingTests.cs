using System.Buffers.Binary;
using System.Text;
using Cinema.Shared.Capture;
using Cinema.Shared.Ipc;
using Cinema.Shared.Player;

namespace Cinema.Tests;

public class IpcFramingTests
{
    private static async Task<IpcMessage?> RoundTrip(IpcMessage message)
    {
        using var ms = new MemoryStream();
        await IpcFraming.WriteAsync(ms, message, CancellationToken.None);
        ms.Position = 0;
        return await IpcFraming.ReadAsync(ms, CancellationToken.None);
    }

    public static TheoryData<IpcMessage> ValidMessages() =>
    [
        new Hello(1, IpcValidator.NewToken(), 1234),
        new Welcome(1, 0x1234_5678_9ABCL),
        new ListSources(),
        new SourceList([new CaptureSourceInfo("monitor:DISPLAY1", CaptureSourceKind.Monitor, "Monitor 1", null, 1920, 1080, true, false),
                        new CaptureSourceInfo("window:1A2B", CaptureSourceKind.Window, "Notepad", "notepad", 800, 600, false, false)]),
        new StartCapture(7, "window:1A2B", new CaptureOptions(true, new CaptureRegion(0, 0, 640, 360), 30)),
        new UpdateCaptureOptions(CaptureOptions.Default),
        new StopCapture(),
        new CaptureSurface(7, "monitor:DISPLAY1", "CinemaCapture_00112233445566778899AABB", 1920, 1080, 3),
        new CaptureSurface(7, "monitor:DISPLAY1", "CinemaCapture_00112233445566778899AABB", 1920, 1080, 3, 0x1A2C),
        new WatchSurface(4, "CinemaCapture_M00112233445566778899AABB", 1280, 720, 2, 0, "CinemaCapture_M00112233445566778899AABB"),
        new UseFrameMemory(4),
        new UseCaptureFrameMemory(7),
        new CaptureStopped(7, StopReason.SourceClosed, "gone"), new CaptureStopped(null, StopReason.EmergencyStop, null),
        new CaptureStats(7, 60, 30, 30, 2, 0.05),
        new IpcError("startFailed", "nope"),
        new Shutdown(),
        new WatchPlayer(true, null), new WatchPlayer(false, @"C:\Program Files\App\app.exe"),
        PlayerStatus.None,
        new PlayerStatus(true, "Spotify.exe", "Spotify", true, PlayerPlayState.Playing, true, true, true, false, "Título 日本", "Artist", [new PlayerApp("Spotify.exe", "Spotify"), new PlayerApp("MSEdge", "Microsoft Edge")]),
        new PlayerCommand(3, PlayerButton.PlayPause, "MSEdge"), new PlayerCommand(4, PlayerButton.Next, null),
        new PlayerCommandResult(3, true, null), new PlayerCommandResult(4, false, "nope"),
    ];

    [Theory]
    [MemberData(nameof(ValidMessages))]
    public async Task Valid_messages_round_trip(IpcMessage message)
    {
        var back = await RoundTrip(message);
        Assert.NotNull(back);
        Assert.Equal(message.GetType(), back.GetType());
        // Records with lists compare by reference, so compare the JSON instead.
        Assert.Equal(Encoding.UTF8.GetString(IpcFraming.Encode(message)), Encoding.UTF8.GetString(IpcFraming.Encode(back)));
    }

    [Fact]
    public async Task Clean_end_of_stream_returns_null()
    {
        using var ms = new MemoryStream();
        Assert.Null(await IpcFraming.ReadAsync(ms, CancellationToken.None));
    }

    [Fact]
    public async Task Truncated_frame_is_rejected()
    {
        var frame = IpcFraming.Encode(new ListSources());
        using var ms = new MemoryStream(frame[..^2]);
        await Assert.ThrowsAsync<InvalidDataException>(() => IpcFraming.ReadAsync(ms, CancellationToken.None));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData((uint)IpcConstants.MaxMessageBytes + 1)]
    public async Task Bad_lengths_are_rejected(uint length)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(header, length);
        using var ms = new MemoryStream(header);
        await Assert.ThrowsAsync<InvalidDataException>(() => IpcFraming.ReadAsync(ms, CancellationToken.None));
    }

    [Theory]
    [InlineData("""{"type":"bogus"}""")]
    [InlineData("""not json""")]
    [InlineData("""{"type":"hello","protocolVersion":1,"token":"short","processId":5}""")]
    [InlineData("""{"type":"startCapture","sourceId":"C:\\evil","options":{"showCursor":false,"maxFps":30}}""")]
    [InlineData("""{"type":"startCapture","sourceId":"monitor:A","options":{"showCursor":false,"maxFps":100000}}""")]
    [InlineData("""{"type":"captureSurface","sourceId":"monitor:A","sharedTextureName":"Global\\Other","width":100,"height":100,"generation":1}""")]
    [InlineData("""{"type":"captureSurface","sourceId":"monitor:A","sharedTextureName":"CinemaCapture_AB","width":99999,"height":100,"generation":1}""")]
    [InlineData("""{"type":"captureStats","sourceFps":"NaN","deliveredFps":1,"framesSkipped":0,"framesDropped":0,"avgCopyMs":0}""")]
    [InlineData("""{"type":"captureStopped","reason":"explode"}""")]
    [InlineData("""{"type":"playerCommand","commandId":1,"button":"format"}""")]
    [InlineData("""{"type":"playerCommand","commandId":0,"button":"next"}""")]
    [InlineData("""{"type":"playerCommand","commandId":1,"button":"next","chosenId":"a\nb"}""")]
    [InlineData("""{"type":"playerCommandResult","commandId":-1,"ok":true}""")]
    [InlineData("""{"type":"watchPlayer","on":true,"chosenId":""}""")]
    [InlineData("""{"type":"playerStatus","available":true,"appId":"x","appName":"x","state":"playing","title":"a\u202eb","apps":[]}""")]
    [InlineData("""{"type":"playerStatus","available":true,"appId":null,"appName":"x","state":"playing","apps":[]}""")]
    [InlineData("""{"type":"playerStatus","available":false,"canNext":true,"state":"stopped","apps":[]}""")]
    [InlineData("""{"type":"playerStatus","available":false,"state":"stopped"}""")]
    [InlineData("""{"type":"startCapture","sessionId":0,"sourceId":"monitor:A","options":{"showCursor":false,"maxFps":30}}""")]
    [InlineData("""{"type":"captureStopped","sessionId":-3,"reason":"error"}""")]
    public void Hostile_payloads_are_rejected(string json)
    {
        Assert.Throws<InvalidDataException>(() => IpcFraming.Decode(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void Tokens_compare_in_constant_time_and_reject_garbage()
    {
        var t = IpcValidator.NewToken();
        Assert.True(IpcValidator.IsToken(t));
        Assert.True(IpcValidator.TokensMatch(t, t));
        Assert.False(IpcValidator.TokensMatch(t, IpcValidator.NewToken()));
        Assert.False(IpcValidator.TokensMatch(t, "zz"));
        Assert.NotEqual(t, IpcValidator.NewToken());
    }
}
