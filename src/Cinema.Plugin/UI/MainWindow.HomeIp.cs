using System.Numerics;
using Cinema.Shared.Live;
using Dalamud.Bindings.ImGui;

namespace Cinema.Plugin.UI;

/// <summary>A130: plain notices that hosting from this PC shows the home IP address to the people invited.</summary>
internal sealed partial class MainWindow
{
    private const string HomeIpPopup = "Your home IP address###CinemaHomeIp";

    private FirstTimeNotice? homeIpFirst;

    /// <summary>Asks once before hosting from this PC is set up or used the first time.</summary>
    private FirstTimeNotice HomeIpFirst => homeIpFirst ??= new FirstTimeNotice(() => config.HomeIpUnderstood, () =>
    {
        config.HomeIpUnderstood = true;
        save();
    });

    /// <summary>Opens the Go live dialog; with Host from this PC, after the first-time notice.</summary>
    private void AskGoLive(bool audioOnlyBroadcast)
    {
        void Open()
        {
            goLiveChecked = false;
            goLiveAudioOnly = audioOnlyBroadcast;
            openGoLive = true;
        }
        if (config.LiveEasyHost) HomeIpFirst.Before(Open);
        else Open();
    }

    private void DrawHomeIpModal()
    {
        if (HomeIpFirst.TakeOpenRequest()) ImGui.OpenPopup(HomeIpPopup);
        if (!BeginDialog(HomeIpPopup, 460)) return;

        ImGui.TextWrapped("Hosting from this PC means people connect straight to it.");
        ImGui.Spacing();
        Point("People you give a room code or invite can find your home IP address. It is in the code.");
        Point("When you host, your IP address is also listed in a public certificate log, and that entry stays there.");
        Point("An IP address shows a rough area and your internet provider, not your name.");
        ImGui.Spacing();
        ImGui.TextWrapped("Share codes only with people you trust. If a room code gets out, make a new one: the old one stops working.");
        ImGui.Spacing();
        if (Theme.Button("I understand", new Vector2(140 * Theme.Scale, 0)))
        {
            ImGui.CloseCurrentPopup();
            HomeIpFirst.Understood();
        }
        ImGui.SameLine();
        if (Theme.Button("Cancel", new Vector2(120 * Theme.Scale, 0)))
        {
            ImGui.CloseCurrentPopup();
            HomeIpFirst.Cancel();
        }
        EndDialog();

        static void Point(string text)
        {
            ImGui.Bullet();
            ImGui.SameLine();
            ImGui.TextWrapped(text);
        }
    }

    /// <summary>The muted line under Copy room code and Copy invite, only when the code leads to this PC.</summary>
    private void DrawHomeIpLine()
    {
        if (!config.LiveEasyHost) return;
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Muted, HomeIpNotice.UnderCode);
        ImGui.PopTextWrapPos();
    }

    /// <summary>True for this PC's current room code when it holds this PC's home address.</summary>
    public bool IsOwnHomeCode(string code) =>
        HomeIpNotice.IsOwnHomeCode(code, config.LiveRoomPassword, hosting.PublicUrl, config.LiveEasyHostUrl);

    /// <summary>Replaces the room code; the old one stops working.</summary>
    public void NewRoomCode()
    {
        config.LiveRoomPassword = RoomCode.NewPassword();
        save();
        roomCodeMessage = "New room code made: the old one no longer works. Copy and share the new one.";
    }
}
