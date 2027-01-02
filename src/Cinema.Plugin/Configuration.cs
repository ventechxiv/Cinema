using Cinema.Shared.Audio;
using Cinema.Shared.Broadcast;
using Cinema.Shared.Capture;
using Cinema.Shared.Screens;
using System.Security.Cryptography;
using Cinema.Shared.Settings;
using Dalamud.Configuration;

namespace Cinema.Plugin;

[Serializable]
public sealed class RegionSetting
{
    public bool Enabled { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;

    public CaptureRegion ToRegion() => new(Math.Max(0, X), Math.Max(0, Y),
        Math.Clamp(Width, CaptureLimits.MinDimension, CaptureLimits.MaxDimension),
        Math.Clamp(Height, CaptureLimits.MinDimension, CaptureLimits.MaxDimension));

    public void Set(CaptureRegion r)
    {
        X = r.X;
        Y = r.Y;
        Width = r.Width;
        Height = r.Height;
    }
}

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public const int MaxStoredRegions = 64;

    /// <summary>3 (A98): own-server keys are stored encrypted.</summary>
    public const int CurrentVersion = 3;

    public int Version { get; set; } = CurrentVersion;

    private static readonly byte[] SecretEntropy = "KittyCast.Configuration.Secrets.v1"u8.ToArray();
    private static byte[] Protect(byte[] data) => ProtectedData.Protect(data, SecretEntropy, DataProtectionScope.CurrentUser);
    private static byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, SecretEntropy, DataProtectionScope.CurrentUser);
    private readonly SecretText apiKey = new(Protect, Unprotect);
    private readonly SecretText apiSecret = new(Protect, Unprotect);
    private string storedKey = "", storedSecret = "";

    /// <summary>
    /// A98: call once after loading. Decrypts the stored keys, or migrates plain-text keys from an older file.
    /// True when the config must be saved now (migration or version bump), so no plain text stays on disk.
    /// </summary>
    public bool LoadSecrets()
    {
        var migrated = apiKey.Load(apiKey.Plain, storedKey) | apiSecret.Load(apiSecret.Plain, storedSecret);
        if (Version >= CurrentVersion && !migrated) return false;
        Version = CurrentVersion;
        return true;
    }

    /// <summary>A98: true when stored keys could not be decrypted (made by another Windows user or PC).</summary>
    public bool OwnServerKeysUnreadable() => apiKey.Unreadable || apiSecret.Unreadable;

    /// <summary>A107: encrypting failed on this PC, so the keys are used until the game closes and not saved.</summary>
    public bool OwnServerKeysNotStored() => apiKey.CannotStore || apiSecret.CannotStore;

    /// <summary>A98: forgets the keys, including ones that could not be decrypted.</summary>
    public void ClearOwnServerKeys()
    {
        apiKey.Clear();
        apiSecret.Clear();
    }

    // Capture
    public bool ShowCursor { get; set; }
    public int MaxFps { get; set; } = 30;
    public string QualityPresetId { get; set; } = QualityPresets.DefaultId;

    /// <summary>Crop regions remembered per source (key: <see cref="RegionMath.KeyFor"/>).</summary>
    public Dictionary<string, RegionSetting> Regions { get; set; } = new();

    // Audio (Phase 2). The microphone's on/off state is deliberately NOT saved: it starts off every time.
    public AudioChoice AudioChoice { get; set; } = AudioChoice.Automatic;
    public string? AudioApplication { get; set; }
    public float AudioVolume { get; set; } = 1f;
    public bool AudioMuted { get; set; }
    public string? MicDeviceId { get; set; }
    public float MicVolume { get; set; } = 1f;
    public bool MicMuted { get; set; }

    // Radio (A108–A110). The microphone's on/off state is NOT saved: it needs its own consent every time.
    public AudioChoice RadioChoice { get; set; } = AudioChoice.Desktop;
    public string? RadioApplication { get; set; }
    public float RadioVolume { get; set; } = 1f;
    public bool RadioMuted { get; set; }
    public RadioQuality RadioQuality { get; set; } = RadioQuality.Standard;
    /// <summary>A121: send sound-only broadcasts without the redundant copy (RED): about half the upload, lost packets are heard.</summary>
    public bool RadioSaveUpload { get; set; }
    public bool RadioTalkOver { get; set; } = true;
    public float RadioTalkOverDepthDb { get; set; } = Ducker.DefaultDepthDb;
    public bool RadioMicNoiseSuppression { get; set; } = true;
    /// <summary>Upload speed in Mbps for the listener estimate (0 = not set). Never sent anywhere.</summary>
    public double RadioUploadMbps { get; set; }

    public RadioPreferences GetRadioPreferences(bool micOn) =>
        new(RadioChoice, RadioApplication, RadioVolume, RadioMuted, micOn, MicDeviceId, MicVolume, MicMuted,
            RadioTalkOver, RadioTalkOverDepthDb, RadioMicNoiseSuppression);

    // World screens (Phase 3). Local only: never sent anywhere.
    /// <summary>Screens per location (key: <see cref="GameLocation.Key"/>).</summary>
    public Dictionary<string, List<StoredScreen>> Screens { get; set; } = new();
    public float ScreenOpacity { get; set; } = 1f;
    public bool ScreenDepthOcclusion { get; set; } = true;
    public bool ScreenUiMask { get; set; } = true;
    public bool ScreenSnap { get; set; }
    public float ScreenSnapMove { get; set; } = 0.25f;
    public float ScreenSnapAngle { get; set; } = 15f;

    // Streaming (Phase 4). No server is built in: the user enters their own.
    public string LiveServerUrl { get; set; } = "";
    /// <summary>
    /// Keys of the user's own server. A98: kept in plain text in memory only; the settings file holds them
    /// encrypted for this Windows user (<see cref="LiveApiKeyProtected"/>). Older files had them here in plain
    /// text: they are still read once, then migrated (see <see cref="LoadSecrets"/>), and never written again.
    /// </summary>
    public string LiveApiKey { get => apiKey.Plain; set => apiKey.Plain = value ?? ""; }
    public string LiveApiSecret { get => apiSecret.Plain; set => apiSecret.Plain = value ?? ""; }
    public bool ShouldSerializeLiveApiKey() => false;
    public bool ShouldSerializeLiveApiSecret() => false;
    /// <summary>A98: the key, encrypted with Windows DPAPI for this Windows user (base64).</summary>
    public string LiveApiKeyProtected { get => apiKey.Stored; set => storedKey = value ?? ""; }
    /// <summary>A98: the secret, encrypted with Windows DPAPI for this Windows user (base64).</summary>
    public string LiveApiSecretProtected { get => apiSecret.Stored; set => storedSecret = value ?? ""; }
    /// <summary>Use the server set up on this PC by tools/hosting: its keys are read from its private folder each time, never copied here.</summary>
    public bool LiveUseThisPc { get; set; }
    public string LiveRoom { get; set; } = "";
    public string WatchRoom { get; set; } = "";
    /// <summary>Name other people in the room see. Empty = see <see cref="UseCharacterFirstName"/>.</summary>
    public string LiveDisplayName { get; set; } = "";
    /// <summary>A166: with no display name set, others see the character's first name. Off = a generic name.</summary>
    public bool UseCharacterFirstName { get; set; } = true;
    /// <summary>Random per-install id for the server (not derived from the character or the PC).</summary>
    public string LiveIdentity { get; set; } = "";
    public float WatchVolume { get; set; } = 1f;
    public bool WatchMuted { get; set; }
    /// <summary>Encode broadcasts on the graphics card (falls back to software on its own if it can't).</summary>
    public bool LiveHardwareEncoder { get; set; } = true;
    /// <summary>The one pasted invite older versions remembered (M3). A116: read once, then moved to <see cref="SavedRooms"/>.</summary>
    public string WatchInvite { get; set; } = "";
    /// <summary>Address guests use (wss://…), when it differs from the one this PC connects to (ws://127.0.0.1:7880 for a server on this PC). Empty = same.</summary>
    public string LiveInviteUrl { get; set; } = "";
    /// <summary>A76: broadcast through easy hosting on this PC (the companion runs the server; keys stay in its folder).</summary>
    public bool LiveEasyHost { get; set; }
    /// <summary>A76: the public wss:// address easy hosting last ran at, so invites can be made before going live.</summary>
    public string LiveEasyHostUrl { get; set; } = "";
    /// <summary>A81: the room code's password (32 hex). Empty = no room code yet; "New room code" replaces it.</summary>
    public string LiveRoomPassword { get; set; } = "";
    /// <summary>A130: the player read, once, that hosting from this PC shows their home IP address to the people they invite.</summary>
    public bool HomeIpUnderstood { get; set; }
    /// <summary>A130: fingerprints of own room codes whose "posted in chat" notice was shown (newest 10).</summary>
    public List<string> HomeCodesMentioned { get; set; } = [];
    /// <summary>A85: the last version whose What's new notes were shown on this install.</summary>
    public string LastSeenChangelog { get; set; } = "";
    /// <summary>A97: right-click invites name the guest by the player's first name (sent to the server). Off = "Guest".</summary>
    public bool InviteUsesFirstName { get; set; }
    /// <summary>
    /// A168: the secret behind the id a host can ban (<see cref="Cinema.Shared.Live.GuestBans.GuestId"/>). Never sent itself. Not
    /// <see cref="LiveIdentity"/>: everyone watching a broadcast of this player can see that one.
    /// </summary>
    public string GuestSecret { get; set; } = "";
    /// <summary>A167: people this host banned, newest first, and the salt of their fingerprints (made on first use).</summary>
    public List<Cinema.Shared.Live.BannedGuest> BannedGuests { get; set; } = [];
    public string BanSalt { get; set; } = "";
    /// <summary>A102, A116: rooms under "My rooms" on Home, newest first, at most 20.</summary>
    public List<Cinema.Shared.Community.SavedRoom> SavedRooms { get; set; } = [];
    /// <summary>A100: a /tell with an invite or code opens the Join prompt.</summary>
    public bool OfferCodesFromTells { get; set; } = true;
    /// <summary>A100: room and screen codes posted in FC, party, alliance and linkshell chat open the prompt.</summary>
    public bool OfferCodesFromGroups { get; set; } = true;
    /// <summary>A158: rooms the player marked join by themselves when their code is posted in chat.</summary>
    public bool AutoJoinTrustedRooms { get; set; }
    /// <summary>Index into the invite lifetimes offered under Share.</summary>
    public int InviteLifetimeIndex { get; set; }

    /// <summary>A116: "went live" notifications at all (each saved room has its own switch too).</summary>
    public bool NotifyRoomsLive { get; set; } = true;
    /// <summary>A115: show the technical settings and numbers.</summary>
    public bool ShowAdvanced { get; set; }

    // Privacy
    public bool IndicatorLocked { get; set; }
    /// <summary>A180: a dot and a word until pointed at. There is no setting that hides it.</summary>
    public bool IndicatorSmall { get; set; }

    // A90: corner screen (picture-in-picture that stays on screen while you move)
    public bool CornerScreen { get; set; }
    /// <summary>Locked: it can't be moved or resized, and clicks pass through it to the game.</summary>
    public bool CornerScreenLocked { get; set; }
    public float CornerScreenOpacity { get; set; } = 1f;

    // A129: the media player window (its position is kept by ImGui, like the other windows')
    /// <summary>Open it when a capture starts from an app with media controls, and close it after.</summary>
    public bool PlayerAutoOpen { get; set; } = true;
    public bool PlayerMinimised { get; set; }
    /// <summary>Locked: it can't be dragged; the buttons still work.</summary>
    public bool PlayerLocked { get; set; }
    public bool PlayerWithHiddenUi { get; set; }
    /// <summary>Two small ears on the player's top edge.</summary>
    public bool CatEars { get; set; } = true;

    /// <summary>Creates the random install id on first use.</summary>
    public string EnsureLiveIdentity()
    {
        if (LiveIdentity.Length != 32 || !LiveIdentity.All(char.IsAsciiHexDigitLower))
            LiveIdentity = Guid.NewGuid().ToString("N");
        return LiveIdentity;
    }

    public RegionSetting RegionFor(CaptureSourceInfo source)
    {
        var key = RegionMath.KeyFor(source);
        if (!Regions.TryGetValue(key, out var setting))
        {
            if (Regions.Count >= MaxStoredRegions)
            {
                // Forget an unused entry first; otherwise the oldest.
                var victim = Regions.FirstOrDefault(kv => !kv.Value.Enabled).Key ?? Regions.Keys.First();
                Regions.Remove(victim);
            }
            setting = new RegionSetting();
            Regions[key] = setting;
        }
        return setting;
    }

    public AudioPreferences GetAudioPreferences(bool micOn) =>
        new(AudioChoice, AudioApplication, AudioVolume, AudioMuted, micOn, MicDeviceId, MicVolume, MicMuted);

    public CaptureOptions ToCaptureOptions(CaptureSourceInfo? source, AudioOptions? audio = null)
    {
        CaptureRegion? region = null;
        if (source is not null && Regions.TryGetValue(RegionMath.KeyFor(source), out var r) && r.Enabled)
            region = r.ToRegion();
        return new CaptureOptions(ShowCursor, region, Math.Clamp(MaxFps, CaptureLimits.MinFps, CaptureLimits.MaxFps), audio);
    }
}
