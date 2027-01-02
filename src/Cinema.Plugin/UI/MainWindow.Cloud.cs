using System.Net.Http.Headers;
using System.Text;
using Cinema.Shared.Broadcast;
using Cinema.Shared.Hosting;
using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>
/// A175: going live through the player's own LiveKit Cloud project. A176: in everyone's Settings, and offered under a
/// hosting error that says the connection has no address of its own (CGNAT).
/// </summary>
internal sealed partial class MainWindow
{
    private static readonly HttpClient CloudHttp = SafeHttp.Create(TimeSpan.FromSeconds(15), "Online server check", m => DiagnosticLog?.Invoke(m));

    private sealed record CloudEntry(string Url, string Key, string Secret);

    private bool cloudOpen;
    private bool cloudForSharedAddress; // opened from that error, so the steps say why
    private string cloudUrl = "", cloudKey = "", cloudSecret = "";
    private Task<string?>? cloudCheck;
    private CloudEntry? cloudChecking;
    private string? cloudMessage;
    private bool cloudMessageIsError;

    /// <summary>An online server is set up (maybe not used now, see <see cref="UsesCloud"/>).</summary>
    private bool HasCloud => !config.LiveUseThisPc && CloudServer.IsCloud(config.LiveServerUrl);

    /// <summary>Going live goes through the online server.</summary>
    private bool UsesCloud => !config.LiveEasyHost && HasCloud;

    private string StopToChange => live.IsLive ? "Stop the broadcast to change this." : "Hosting is starting. To change this, stop hosting first (Settings, Host from this PC).";

    /// <summary>Live, or about to be: where the broadcast goes must not change now.</summary>
    private bool CloudBusy => live.IsLive || AutoRun.IsWaiting;

    /// <summary>The way out, under a hosting error that says this connection shares its address. Nothing for other errors.</summary>
    private void OfferCloud(string? problem, string id)
    {
        if (UsesCloud || !HostPlan.IsSharedAddressProblem(problem)) return;
        if (HasCloud)
        {
            // A179: already set up, so one press is enough.
            ImGui.BeginDisabled(CloudBusy);
            if (Theme.Button($"Use my online server instead##cloudOffer-{id}")) UseCloud();
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Turns off Broadcast through this PC. You then go live through your online server.");
            return;
        }
        if (Theme.Button($"Use an online server instead##cloudOffer-{id}"))
        {
            cloudForSharedAddress = true;
            OpenCloud();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Free with your own LiveKit account, up to a monthly limit. The steps open in Settings, below Host from this PC.");
    }

    private int cloudScrollFrames;

    /// <summary>Opens the steps and moves the page to them (A179: they were easy to miss below the button).</summary>
    private void OpenCloud()
    {
        cloudOpen = true;
        cloudScrollFrames = 3; // the cards above only know their height after they were drawn once
        if (view != MainView.Settings) Show(MainView.Settings);
    }

    private void UseCloud()
    {
        config.LiveEasyHost = false;
        save();
        liveMessage = null; // the hosting error is dealt with
        (cloudMessage, cloudMessageIsError) = ("Your online server is used now. Go live on Share.", false);
    }

    private void DrawCloudCard()
    {
        Card("setCloud", DrawCloud);
        if (cloudScrollFrames <= 0) return;
        cloudScrollFrames--;
        ImGui.SetScrollHereY(0); // to the top of the last item, so after the card
    }

    private void DrawCloudInviteNote()
    {
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, "Inviting friends");
        ImGui.TextColored(Theme.Muted, "Room codes don't work with an online server, so each friend needs their own invite. Make one below, "
            + "or right-click a player in game and choose Invite to KittyCast.");
    }

    private void DrawCloud()
    {
        ImGui.TextColored(Theme.Accent, "Online server (LiveKit Cloud)");
        if (HasCloud) DrawCloudInUse();
        else if (cloudOpen) DrawCloudSetup();
        else DrawCloudIntro();
        if (cloudMessage is not null) ImGui.TextColored(cloudMessageIsError ? Theme.Warn : Theme.Good, cloudMessage);
    }

    /// <summary>A176: closed, for everyone: what it is and what it costs them, so they can choose between this and hosting.</summary>
    private void DrawCloudIntro()
    {
        ImGui.TextColored(Theme.Muted, "Another way to go live, if you can't or don't want to host from this PC. Your stream goes through a free LiveKit account of your own: "
            + "no router or firewall setup, and your friends don't get your home IP address. It has a monthly limit, and friends join with invites, not a room code.");
        if (Theme.Button("Set up an online server##cloudSetup")) cloudOpen = true;
    }

    private void DrawCloudInUse()
    {
        ImGui.TextColored(UsesCloud ? Theme.Good : Theme.Muted, UsesCloud
            ? $"You go live through {SafeLabel(LiveText.ServerLabel(config.LiveServerUrl, "your online server"))}."
            : "Set up, but not used while Broadcast through this PC is on.");
        if (config.LiveApiKey.Length == 0 || config.LiveApiSecret.Length == 0)
            ImGui.TextColored(Theme.Warn, "Its key or secret is missing, or can't be read on this PC. Press Remove, then set it up again.");
        else if (config.OwnServerKeysNotStored())
            ImGui.TextColored(Theme.Warn, "This system can't store the keys encrypted, so they work until the game closes and are not saved.");
        if (UsesCloud && ImGui.CollapsingHeader("How to use it##cloudHow", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.TextWrapped("1. On Share, start your capture or your sound, type a room name and press Go live.");
            ImGui.TextWrapped("2. Under Invite a viewer on Share, type a friend's name, press Copy invite to clipboard and send it to them privately. Make one for each friend.");
            ImGui.TextWrapped("3. Your friend pastes it on Home in KittyCast and presses Join. They don't need a LiveKit account.");
            ImGui.TextWrapped("4. When you're done, press Stop broadcast and ask everyone to leave the room: people who stay in it use up your free minutes.");
        }
        DrawCloudAllowance();

        ImGui.BeginDisabled(CloudBusy);
        if (!UsesCloud)
        {
            if (Theme.MainButton("Use my online server##cloudUse")) UseCloud();
        }
        if (Theme.SmallButton("Remove##cloudRemove"))
        {
            ForgetOwnServer();
            cloudOpen = true; // still reachable, to set it up again
            (cloudMessage, cloudMessageIsError) = ("Removed from KittyCast. Your LiveKit account is still there, and so are its keys: delete them on LiveKit's website if you don't need them.", false);
        }
        ImGui.EndDisabled();
        if (CloudBusy) ImGui.TextColored(Theme.Muted, StopToChange);
    }

    private void DrawCloudSetup()
    {
        ImGui.TextWrapped((cloudForSharedAddress ? "Your internet provider seems to share your address with other customers, so friends can't reach your PC. " : "")
            + "With a free LiveKit account of your own, you can go live through LiveKit's servers instead of this PC.");
        ImGui.Spacing();
        ImGui.TextWrapped("1. Make a free account on LiveKit's website and create a project there. Any name will do.");
        if (Theme.SmallButton("Open cloud.livekit.io##cloudSite")) Dalamud.Utility.Util.OpenLink(CloudServer.SignUpUrl);
        ImGui.TextColored(Theme.Muted, "You can ignore \"Build an agent\" there: that is for AI voice bots.");
        ImGui.TextWrapped("2. Open your API keys there and create a new key. Any name will do.");
        if (Theme.SmallButton("Open my API keys##cloudKeysPage")) Dalamud.Utility.Util.OpenLink(CloudServer.KeysUrl);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("If it opens something else: on LiveKit's website, open Settings, then API keys.");
        ImGui.TextWrapped("3. Copy the address (WebSocket URL), the key and the secret, together or one at a time, and press this after each copy:");
        if (Theme.Button("Paste what I copied##cloudPaste")) PasteCloud();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Looks at what you copied last, once, and fills in the boxes below. Nothing is sent until you press Check and use.");
        ImGui.TextColored(Theme.Muted, "No secret to be seen? LiveKit shows it only when the key is made. Create another key, and copy both the new key and its secret straight away.");
        ImGui.TextWrapped("4. Press Check and use.");

        var width = 300 * Theme.Scale;
        ImGui.SetNextItemWidth(width);
        ImGui.InputTextWithHint("Address (WebSocket URL)##cloudUrl", "wss://your-project.livekit.cloud", ref cloudUrl, LiveLimits.MaxUrlLength);
        ImGui.SetNextItemWidth(width);
        ImGui.InputText("API key##cloudKey", ref cloudKey, 128);
        ImGui.SetNextItemWidth(width);
        ImGui.InputText("API secret##cloudSecret", ref cloudSecret, 256, ImGuiInputTextFlags.Password);

        ImGui.TextColored(Theme.Warn, "Never share the key or secret: whoever has them controls your LiveKit project.");
        ImGui.TextColored(Theme.Muted, "Your picture, sound and name in the room then go through LiveKit, an outside company, which also sees the internet "
            + "address of you and everyone watching. Your friends don't get yours.");
        DrawCloudAllowance();
        if (config.LiveEasyHost) ImGui.TextColored(Theme.Muted, "This turns off Broadcast through this PC. You can switch back any time.");
        if (HasOwnServerSettings) ImGui.TextColored(Theme.Warn, "This replaces your own server's settings (under Advanced).");

        var busy = cloudCheck is not null;
        ImGui.BeginDisabled(busy || CloudBusy);
        if (Theme.MainButton(busy ? "Asking LiveKit…##cloudSave" : "Check and use##cloudSave")) StartCloudCheck();
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (Theme.SmallButton("Close##cloudClose"))
        {
            cloudOpen = cloudForSharedAddress = false;
            (cloudCheck, cloudChecking, cloudMessage) = (null, null, null);
            cloudUrl = cloudKey = cloudSecret = "";
        }
        if (CloudBusy) ImGui.TextColored(Theme.Muted, StopToChange);
    }

    private void DrawCloudAllowance()
    {
        var kbps = QualityPresets.Get(config.QualityPresetId).TargetKbps;
        ImGui.TextColored(Theme.Muted, $"Free each month: {CloudServer.FreeMinutes:N0} minutes, counting everyone in the room (about {CloudServer.FreeMinutes / 60} hours shared between you all), "
            + $"and {CloudServer.FreeGigabytes} GB. At your picture quality that is about {CloudServer.FreeHours(kbps, 1)} hours with one viewer, or {CloudServer.FreeHours(kbps, 5)} hours with five. Sound only uses far less. "
            + "When it runs out, LiveKit stops until next month. Check their website for the current limits.");
    }

    /// <summary>A177: fills in what the clipboard holds. Read only when the button is pressed.</summary>
    private void PasteCloud()
    {
        var (url, key, secret) = CloudServer.FindPasted(ImGui.GetClipboardText());
        cloudMessageIsError = true;
        if (url is null && key is null && secret is null)
        {
            cloudMessage = "KittyCast can't tell a LiveKit address, key or secret from what you copied: there is none, or there are several. Copy them one at a time.";
            return;
        }
        // Never empties a box: the secret may have been copied first, and LiveKit won't show it again.
        cloudUrl = url ?? cloudUrl;
        cloudKey = key ?? cloudKey;
        cloudSecret = secret ?? cloudSecret;
        var missing = new List<string>();
        if (cloudUrl.Trim().Length == 0) missing.Add("the address");
        if (cloudKey.Trim().Length == 0) missing.Add("the API key");
        if (cloudSecret.Trim().Length == 0) missing.Add("the API secret");
        cloudMessageIsError = false;
        cloudMessage = missing.Count == 0 ? "All three are filled in. Press Check and use." : $"Got it. Still to copy: {string.Join(" and ", missing)}.";
    }

    private void StartCloudCheck()
    {
        var (key, secret) = (cloudKey.Trim(), cloudSecret.Trim());
        cloudMessageIsError = true;
        if (!CloudServer.TryAddress(cloudUrl, out var url, out cloudMessage)) return;
        if ((cloudMessage = CloudServer.KeyProblem(key, secret)) is not null) return;
        cloudChecking = new CloudEntry(url, key, secret);
        cloudCheck = CheckCloudAsync(cloudChecking);
    }

    private static async Task<string?> CheckCloudAsync(CloudEntry entry)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, CloudServer.CheckUri(entry.Url));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CloudServer.CheckToken(entry.Key, entry.Secret, DateTimeOffset.UtcNow));
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var response = await CloudHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            return CloudServer.CheckProblem((int)response.StatusCode);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            DiagnosticLog?.Invoke($"Online server check failed ({e.GetType().Name}).");
            return "Could not reach LiveKit. Check the address and your internet connection.";
        }
    }

    /// <summary>Once per frame: a finished check saves the server, or says why not.</summary>
    private void UpdateCloud()
    {
        if (cloudCheck is not { IsCompleted: true } done || cloudChecking is not { } entry) return;
        (cloudCheck, cloudChecking) = (null, null);
        var problem = done.IsCompletedSuccessfully ? done.Result : "The check failed. Try again.";
        if (problem is null && CloudBusy) problem = "You went live meanwhile. Stop the broadcast, then press Check and use again.";
        (cloudMessage, cloudMessageIsError) = (problem, true);
        if (problem is not null) return;
        config.ClearOwnServerKeys(); // also forgets that older ones could not be read
        config.LiveServerUrl = entry.Url;
        config.LiveApiKey = entry.Key;
        config.LiveApiSecret = entry.Secret;
        config.LiveInviteUrl = "";
        config.LiveUseThisPc = false;
        config.LiveEasyHost = false;
        save();
        cloudUrl = cloudKey = cloudSecret = "";
        liveMessage = null; // the hosting error that led here
        goLiveChecked = false; // a Go live question that is open now names another server: agree again
        (cloudMessage, cloudMessageIsError) = ("It works. How to use it is above.", false);
    }
}
