using System.Diagnostics;
using System.Numerics;
using Cinema.Plugin.Rendering;
using Cinema.Shared.Screens;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using TerritoryType = Lumina.Excel.Sheets.TerritoryType;
using World = Lumina.Excel.Sheets.World;

namespace Cinema.Plugin.Screens;

/// <summary>
/// World screens: which location the player is in, that location's layout (with undo), saving it,
/// and drawing it each frame. Everything runs on the draw thread. Local only: screens are seen by
/// this player alone and are never written to housing data or sent anywhere.
/// </summary>
internal sealed class ScreenService : IDisposable
{
    private static readonly long SaveDelayTicks = Stopwatch.Frequency; // at most one config write per second while editing

    private readonly IDalamudPluginInterface pi;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly IObjectTable objects;
    private readonly IDataManager data;
    private readonly Configuration config;
    private readonly Action save;
    private WorldScreenRenderer? renderer;
    private bool dirty;
    private long lastSave;

    public ScreenService(IDalamudPluginInterface pi, IClientState clientState, IPlayerState playerState, IGameGui gameGui,
        IObjectTable objects, IDataManager data, Configuration config, Action save)
    {
        this.pi = pi;
        this.clientState = clientState;
        this.playerState = playerState;
        this.objects = objects;
        this.data = data;
        this.config = config;
        this.save = save;
        View = new GameView(gameGui, objects);
    }

    public GameView View { get; }
    public WorldScreenRenderer? Renderer => renderer;
    public GameLocation? Location { get; private set; }
    public string LocationLabel { get; private set; } = "Not in the world.";
    public ScreenLayout? Layout { get; private set; }

    /// <summary>Set when a new location can't be saved (too many locations stored).</summary>
    public string? StorageProblem { get; private set; }

    public bool CanAddHere => Layout is { CanAdd: true } && Location is { } l && ScreenStore.CanStore(config.Screens, l.Key);

    /// <summary>
    /// Empty screens (nothing playing) are only drawn while the Screens tab is open, so they can be
    /// placed; otherwise they would sit in the world as black slabs (A67). The tab calls
    /// <see cref="KeepEmptyScreensVisible"/> every frame it is drawn.
    /// </summary>
    private long showEmptyUntil;

    public void KeepEmptyScreensVisible() => showEmptyUntil = Environment.TickCount64 + 500;

    /// <summary>Called once per frame from UiBuilder.Draw, before plugin windows are drawn.</summary>
    public void Draw(nint videoSrv, int videoWidth, int videoHeight)
    {
        RefreshLocation();
        FlushSave(force: false);

        if (Layout is not { } layout || !layout.Screens.Any(s => s.Visible)) return;
        if (videoSrv == 0 && Environment.TickCount64 > showEmptyUntil) return; // nothing to show (A67)
        View.UseDepth = config.ScreenDepthOcclusion;
        View.UseUiMask = config.ScreenUiMask;
        if (!View.TryRead(out var frame)) return;

        renderer ??= new WorldScreenRenderer(pi.UiBuilder.DeviceHandle);
        var aspect = videoWidth > 0 && videoHeight > 0 ? videoWidth / (float)videoHeight : ScreenLimits.DefaultAspect;
        // Every screen mirrors the one local preview texture: no extra copies per screen.
        renderer.Render(frame, layout.Screens, videoSrv, aspect, config.ScreenOpacity);
    }

    public bool TryGetPlayer(out Vector3 position, out float rotation)
    {
        if (objects.LocalPlayer is { } p)
        {
            position = p.Position;
            rotation = p.Rotation;
            return true;
        }
        position = default;
        rotation = 0;
        return false;
    }

    /// <summary>The aspect the screens are drawn with, for the editor's size readout.</summary>
    public static float AspectOf(int width, int height) =>
        width > 0 && height > 0 ? width / (float)height : ScreenLimits.DefaultAspect;

    private unsafe void RefreshLocation()
    {
        GameLocation? now = null;
        if (clientState.IsLoggedIn && clientState.TerritoryType != 0)
        {
            var housing = HousingManager.Instance();
            var ward = housing is null ? -1 : housing->GetCurrentWard();
            var world = playerState.CurrentWorld.RowId;
            now = ward >= 0 && housing is not null
                ? new GameLocation(clientState.TerritoryType, world, true, housing->GetCurrentDivision(), ward,
                    housing->GetCurrentPlot(), housing->IsInside() ? housing->GetCurrentRoom() : 0)
                : new GameLocation(clientState.TerritoryType, world, false, 0, 0, 0, 0);
        }

        if (Equals(now, Location)) return;
        FlushSave(force: true);
        if (Layout is not null) Layout.Changed -= OnLayoutChanged;
        Location = now;
        StorageProblem = null;
        if (now is null)
        {
            Layout = null;
            LocationLabel = "Not in the world.";
            return;
        }
        Layout = new ScreenLayout(now.Key, ScreenStore.Load(config.Screens, now.Key));
        Layout.Changed += OnLayoutChanged;
        LocationLabel = Describe(now);
    }

    public string Describe(GameLocation l)
    {
        var zone = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(l.Territory) is { } t
            ? t.PlaceName.ValueNullable?.Name.ExtractText()
            : null;
        if (string.IsNullOrEmpty(zone)) zone = $"Zone {l.Territory}";
        if (!l.IsHousing) return zone;
        var world = data.GetExcelSheet<World>().GetRowOrDefault(l.World)?.Name.ExtractText() is { Length: > 0 } w ? w : $"World {l.World}";
        var place = l.Plot >= 0 ? $"plot {l.Plot + 1}" : "ward";
        var room = l.Room > 0 ? $", room {l.Room}" : "";

        return $"{zone}, {world}, ward {l.Ward + 1}, {place}{room}";
    }

    /// <summary>A89: true when a shared layout is for the place the player is standing in.</summary>
    public bool IsHere(GameLocation l) => Location is { } here && here.Key == l.Key;

    /// <summary>A89: how many screens are saved for a place (to say what a shared layout would replace).</summary>
    public int SavedScreensAt(GameLocation l) =>
        IsHere(l) && Layout is { } layout ? layout.Screens.Count : ScreenStore.Load(config.Screens, l.Key).Count;

    /// <summary>
    /// A89: uses a shared layout. Here it replaces the current screens as one undo step; for another place it
    /// is saved for that place and shows up when the player goes there. Returns what happened, for the UI.
    /// </summary>
    public string UseShared(ScreenCodeInfo info)
    {
        var n = info.Screens.Count;
        var what = n == 1 ? "1 screen" : $"{n} screens";
        if (IsHere(info.Location) && Layout is { } layout)
        {
            layout.ReplaceAll(info.Screens);
            return $"Placed {what} here. Undo (Screens tab) brings yours back.";
        }
        if (!ScreenStore.Save(config.Screens, info.Location.Key, info.Screens))
            return $"Screens are saved for {ScreenLimits.MaxLocations} places already. Remove the screens of a place you no longer use, then try again.";
        save();
        return $"Saved {what} for {Describe(info.Location)}. They appear when you go there.";
    }

    private void OnLayoutChanged() => dirty = true;

    private void FlushSave(bool force)
    {
        if (!dirty || Layout is null || Location is null) return;
        if (!force && Stopwatch.GetTimestamp() - lastSave < SaveDelayTicks) return;
        dirty = false;
        lastSave = Stopwatch.GetTimestamp();
        if (!ScreenStore.Save(config.Screens, Location.Key, Layout.Screens))
        {
            StorageProblem = $"Screens are saved for {ScreenLimits.MaxLocations} places already. Remove the screens of a place you no longer use to save this one.";
            return;
        }
        save();
    }

    public void Dispose()
    {
        FlushSave(force: true);
        if (Layout is not null) Layout.Changed -= OnLayoutChanged;
        renderer?.Dispose();
        renderer = null;
    }
}
