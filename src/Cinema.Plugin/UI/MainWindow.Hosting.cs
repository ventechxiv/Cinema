using System.Numerics;
using Cinema.Shared.Hosting;
using Cinema.Shared.Ipc;
using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>
/// A76 easy hosting: "Host from this PC" in Settings. The companion runs the server; this side sets it up,
/// starts it when the player goes live, stops it after, and puts the host's public address into invites.
/// </summary>
internal sealed partial class MainWindow
{
    private Cinema.Shared.Hosting.HostAutoRun? autoRun;
    private Cinema.Shared.Hosting.HostAutoRun AutoRun => autoRun ??= new Cinema.Shared.Hosting.HostAutoRun(hosting);

    private (string Key, string Secret)? hostKeys;
    private long? hostKeysReadAt;

    /// <summary>The address this PC's broadcast and own watching connect to.</summary>
    private string ConnectUrl => config.LiveEasyHost ? HostPlan.LocalUrl : config.LiveServerUrl;

    /// <summary>Easy hosting's keys, from its folder (re-read at most every few seconds, always before signing).</summary>
    private (string Key, string Secret)? ReadHostKeys(bool fresh)
    {
        if (fresh || hostKeysReadAt is not { } at || Environment.TickCount64 - at > 5000)
        {
            hostKeysReadAt = Environment.TickCount64;
            try
            {
                var path = Path.Combine(HostPlan.DefaultDir, HostPlan.KeysFileName);
                hostKeys = File.Exists(path) ? HostPlan.ParseKeys(File.ReadAllText(path)) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                hostKeys = null;
            }
        }
        return hostKeys;
    }

    /// <summary>A137: the room named in the Go live question; editing the box while hosting starts doesn't change it.</summary>
    private string confirmedRoom = "";

    /// <summary>Go live confirmed: start hosting first when needed, then broadcast once it runs.</summary>
    private void ConfirmGoLive()
    {
        liveMessage = null;
        confirmedRoom = config.LiveRoom;
        if (!config.LiveEasyHost || (goLiveAudioOnly
                ? AutoRun.Begin(Cinema.Shared.Ipc.LiveMode.AudioOnly, audioOnly.ActiveSessionId)
                : AutoRun.Begin(Cinema.Shared.Ipc.LiveMode.Video, controller.ActiveSessionId))) SendGoLive();
    }

    private void SendGoLive()
    {
        var token = MintToken(confirmedRoom, publish: true);
        var region = config.ToCaptureOptions(controller.ActiveSource).Region;
        var result = token is null
            ? GoLiveResult.InvalidSettings
            : goLiveAudioOnly // A110: Radio publishes the audio-only session at its preset, no picture
                ? live.RequestGoLive(true, audioOnly.ActiveSessionId, ConnectUrl, token, confirmedRoom, LiveVideo(), null, true,
                    Cinema.Shared.Ipc.LiveMode.AudioOnly, Cinema.Shared.Audio.RadioAudio.BitrateKbps(config.RadioQuality), !config.RadioSaveUpload)
                : live.RequestGoLive(true, controller.ActiveSessionId, ConnectUrl, token, confirmedRoom, LiveVideo(), region, controller.Options.Audio is not null);
        liveMessage = result == GoLiveResult.Sent ? null : Describe(result);
        if (result != GoLiveResult.Sent) AutoRun.GoLiveFailed();
    }

    /// <summary>Once per frame, window open or not.</summary>
    public void UpdateFrame()
    {
        TryPendingJoin(); // A78
        UpdateRoomCodes(); // A81
        UpdateCommunity(); // A102, A104, A116
        UpdateHosting();
        UpdateCloud(); // A175
    }

    /// <summary>Once per frame (Plugin.UpdateLive): finishes a waiting Go live, stops hosting after its broadcast, remembers the address.</summary>
    private void UpdateHosting()
    {
        if (hosting.PublicUrl is { } url && url != config.LiveEasyHostUrl)
        {
            config.LiveEasyHostUrl = url;
            save();
        }

        switch (AutoRun.Update(live.IsLive, controller.ActiveSessionId, audioOnly.ActiveSessionId, out var failure))
        {
            case Cinema.Shared.Hosting.HostAutoRun.Step.GoLiveNow:
                SendGoLive();
                break;
            case Cinema.Shared.Hosting.HostAutoRun.Step.Failed:
                liveMessage = failure;
                break;
        }
    }

    private static string StateLabel(HostState s) => s switch
    {
        HostState.NotSetUp => "Not set up",
        HostState.Preparing => "Setting up…",
        HostState.Ready => "Ready (not running)",
        HostState.Starting => "Starting…",
        HostState.Running => "● Hosting",
        HostState.Stopping => "Stopping…",
        HostState.Failed => "Problem",
        _ => s.ToString(),
    };

    private void DrawHostSettings()
    {
        ImGui.TextColored(Theme.Accent, "Host from this PC");
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, "Lets friends watch your broadcasts without anyone running a server. Your PC becomes the server "
            + "while you are live: KittyCast opens three ports on your router, and closes them when you stop.");
        ImGui.PopTextWrapPos();

        if (controller.State is Cinema.Shared.Capture.CaptureState.Offline or Cinema.Shared.Capture.CaptureState.Connecting)
        {
            ImGui.TextColored(Theme.Muted, "Waiting for KittyCast's capture companion…");
            return;
        }

        var status = hosting.Status;
        var state = hosting.State;
        var color = state switch { HostState.Running => Theme.Live, HostState.Failed => Theme.Warn, HostState.Ready => Theme.Good, _ => Theme.Muted };
        ImGui.TextColored(color, "Status: " + (status is null ? "checking…" : StateLabel(state)));
        if (status?.Detail is { } detail && state is HostState.Failed or HostState.Starting or HostState.Preparing or HostState.Stopping)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(state == HostState.Failed ? Theme.Warn : Theme.Muted, SafeLabel(detail));
            ImGui.PopTextWrapPos();
            if (state == HostState.Failed) OfferCloud(detail, "host"); // A175
        }
        if (state == HostState.Preparing && status!.Percent >= 0)
            ImGui.ProgressBar(status.Percent / 100f, new Vector2(ImGui.GetContentRegionAvail().X, 0), $"{status.Percent}%");

        // Step 1: download and check the two server programs (about 38 MB), make the keys.
        if (state != HostState.Preparing && status?.Prepared != true)
        {
            if (Theme.MainButton("1. Set up hosting##hostPrepare")) HomeIpFirst.Before(hosting.Prepare); // A130
            ImGui.TextColored(Theme.Muted, $"Downloads two free server programs (about {HostPlan.Programs.Sum(p => p.ApproxBytes) / 1_000_000} MB) and checks them.");
            return;
        }
        if (state == HostState.Preparing) return;

        // Step 2: one Windows permission prompt for the firewall.
        if (status?.FirewallReady != true)
        {
            var waiting = status?.Detail == FirewallStep.Checking;
            ImGui.BeginDisabled(waiting);
            if (Theme.MainButton("2. Allow through the Windows firewall##hostFirewall")) hosting.AllowFirewall();
            ImGui.EndDisabled();
            ImGui.PushTextWrapPos(0);
            // A133: this step used to fail without a word. (A Failed state already shows its detail above.)
            if (state != HostState.Failed && FirewallStep.IsFirewallText(status?.Detail))
                ImGui.TextColored(waiting ? Theme.Muted : Theme.Warn, SafeLabel(status!.Detail!));
            else
                ImGui.TextColored(Theme.Muted, "Windows asks for permission once. Click Yes.");
            ImGui.PopTextWrapPos();
            return;
        }

        // Step 3: use it.
        var use = config.LiveEasyHost;
        // A181: not between the Go live question and the end of the broadcast, or it would go somewhere the question didn't name.
        ImGui.BeginDisabled(CloudBusy);
        if (ImGui.Checkbox("Broadcast through this PC##hostUse", ref use))
        {
            config.LiveEasyHost = use;
            cloudMessage = null;
            save();
        }
        ImGui.EndDisabled();
        if (CloudBusy) ImGui.TextColored(Theme.Muted, StopToChange);
        ImGui.TextColored(Theme.Muted, use
            ? "Going live starts hosting by itself and stopping the broadcast stops it."
            : UsesCloud ? "Off: you go live through your online server (below)."
            : "Turn this on to go live through your own PC instead of your own server (Advanced).");

        if (state is HostState.Running or HostState.Starting)
        {
            if (Theme.SmallButton("Stop hosting##hostStop")) { AutoRun.Forget(); hosting.Stop(); }
            if (live.IsLive) { ImGui.SameLine(); ImGui.TextColored(Theme.Muted, "(viewers will be disconnected)"); }
        }
        else if (state is HostState.Ready or HostState.Failed)
        {
            if (Theme.SmallButton("Test hosting now##hostTest")) HomeIpFirst.Before(hosting.Start);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Starts hosting to check your router works. Going live uses it, and stopping the broadcast stops it.");
            if (state == HostState.Failed) { ImGui.SameLine(); if (Theme.SmallButton("Set up again##hostRePrepare")) HomeIpFirst.Before(hosting.Prepare); }
        }
        DrawVpnHelp(state);
    }

    private volatile string? activeVpn;
    private long nextVpnCheck;
    private string? vpnCopied;

    /// <summary>A161: what to change in the VPN app, while one is on. Open after a failure a VPN can cause, else folded away.</summary>
    private void DrawVpnHelp(HostState state)
    {
        if (Environment.TickCount64 >= nextVpnCheck)
        {
            nextVpnCheck = Environment.TickCount64 + 10_000;
            _ = Task.Run(() => activeVpn = VpnHelp.FindActive());
        }
        if (activeVpn is not { } vpn) return;

        ImGui.Spacing();
        if (state == HostState.Running)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Theme.Warn, "A VPN is on. If friends can't get in, it may be the VPN: see the steps below.");
            ImGui.PopTextWrapPos();
        }
        if (state == HostState.Failed && VpnHelp.MayCause(hosting.Status?.Detail))
            ImGui.TextColored(Theme.Warn, vpn == VpnHelp.Unnamed ? "A VPN is on, and it may be the cause:" : $"{vpn} is on, and it may be the cause:");
        else if (!ImGui.CollapsingHeader("Hosting with a VPN on##hostVpn"))
            return;

        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, "To host with the VPN on, set these once in its app:");
        var steps = VpnHelp.Steps(vpn);
        for (var i = 0; i < steps.Count; i++) ImGui.TextUnformatted($"{i + 1}. {steps[i]}");
        ImGui.PopTextWrapPos();

        if (Theme.SmallButton("Copy Caddy's path##hostVpnCaddy")) { ImGui.SetClipboardText(VpnHelp.ProgramPath(HostPlan.Caddy)); vpnCopied = "Caddy's path copied."; }
        ImGui.SameLine();
        if (Theme.SmallButton("Copy LiveKit's path##hostVpnLiveKit")) { ImGui.SetClipboardText(VpnHelp.ProgramPath(HostPlan.LiveKit)); vpnCopied = "LiveKit's path copied."; }
        if (vpnCopied is not null) { ImGui.SameLine(); ImGui.TextColored(Theme.Good, vpnCopied); }

        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, "Only what you add there skips the VPN. People with your room code can still find your home IP address, as always when you host.");
        ImGui.PopTextWrapPos();
    }
}
