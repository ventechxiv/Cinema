using Cinema.Shared.Audio;

namespace Cinema.Tests;

public class AppNamesTests
{
    [Fact]
    public void Browsers_get_their_usual_name_and_others_keep_theirs()
    {
        Assert.Equal("Microsoft Edge", AppNames.Label("msedge"));
        Assert.Equal("Google Chrome", AppNames.Label("CHROME"));
        Assert.Equal("Discord", AppNames.Label("Discord"));
        Assert.True(AppNames.IsBrowser("Firefox"));
        Assert.False(AppNames.IsBrowser("msedgewebview2")); // other programs' built-in web views
        Assert.False(AppNames.IsBrowser(null));
    }

    [Fact]
    public void Playing_apps_come_first_then_browsers()
    {
        AudioAppInfo App(string name, bool playing) => new(name.Length, name, playing, false);
        var ordered = AppNames.Order([App("steam", false), App("msedge", false), App("Discord", false), App("vlc", true)]);
        Assert.Equal(["vlc", "msedge", "Discord", "steam"], ordered.Select(a => a.ProcessName));
    }

    [Fact]
    public void Descriptions_and_problems_use_the_usual_name()
    {
        List<AudioAppInfo> apps = [new(7, "msedge", false, false)];
        var prefs = new AudioPreferences(AudioChoice.Application, "msedge", 1f, false, false, null, 1f, false);
        var options = AudioResolver.Resolve(prefs, null, apps, out var problem); // open, not playing yet: allowed
        Assert.Null(problem);
        Assert.Equal((AudioCaptureMode.Application, 7), (options.Mode, options.ProcessId));
        Assert.Equal("Microsoft Edge", RadioAudio.Describe(options, apps));
        Assert.Equal("audio from Microsoft Edge", AudioResolver.Describe(options, null, apps));
        AudioResolver.Resolve(prefs, null, [], out problem);
        Assert.StartsWith("Microsoft Edge ", problem);
    }
}
