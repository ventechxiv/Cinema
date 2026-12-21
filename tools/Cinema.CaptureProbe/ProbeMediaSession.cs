using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;

/// <summary>A129: a silent track of the probe's own that shows up in Windows' media controls, like a music app would.</summary>
internal sealed class ProbeMediaSession : IDisposable
{
    private readonly MediaPlayer player = new() { IsMuted = true, IsLoopingEnabled = true };
    private int nextPresses;

    public int NextPresses => Volatile.Read(ref nextPresses);
    public bool IsPlaying => player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;

    public ProbeMediaSession(string title, string artist)
    {
        const int rate = 8000, bytes = rate * 2 * 30;
        var wav = new MemoryStream();
        var w = new BinaryWriter(wav);
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes); w.Write(new byte[bytes]);
        wav.Position = 0;
        var item = new MediaPlaybackItem(MediaSource.CreateFromStream(wav.AsRandomAccessStream(), "audio/wav"));
        var shown = item.GetDisplayProperties();
        shown.Type = MediaPlaybackType.Music;
        shown.MusicProperties.Title = title;
        shown.MusicProperties.Artist = artist;
        item.ApplyDisplayProperties(shown);
        player.CommandManager.NextBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        player.CommandManager.NextReceived += (_, e) => { e.Handled = true; Interlocked.Increment(ref nextPresses); };
        player.Source = item;
        player.Play();
    }

    public void Dispose()
    {
        player.Source = null;
        player.Dispose();
    }
}
