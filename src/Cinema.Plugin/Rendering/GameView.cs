using System.Numerics;
using Cinema.Shared.Screens;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.UI;
using SceneCameraManager = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CameraManager;

namespace Cinema.Plugin.Rendering;

/// <summary>What the world-screen renderer needs about this frame. Read on the render thread.</summary>
internal readonly record struct FrameView(
    Matrix4x4 ViewProjection,
    Vector2 Viewport,
    nint DepthSrv,
    Vector2 DepthScale,
    bool ReversedZ,
    Vector3 CameraPosition,
    IReadOnlyList<Vector4> UiMasks);

/// <summary>
/// Reads the camera, depth buffer and game UI rectangles from the game (FFXIVClientStructs).
/// The projection is never assumed: each candidate camera matrix is checked against the game's own
/// WorldToScreen for a point near the player, and screens are drawn only when one matches.
/// </summary>
internal sealed unsafe class GameView
{
    public const int MaxMasks = 64;
    private const float MatchTolerancePixels = 3f;
    private const int RecheckFrames = 30;
    private const float LostTolerancePixels = 60f;
    private const int MaxMisses = 5;
    private int misses;

    private readonly IGameGui gameGui;
    private readonly IObjectTable objects;
    private readonly List<Vector4> masks = new(MaxMasks);
    private readonly List<string> maskNames = new(MaxMasks);
    private int candidate = -1; // 0 = View × Projection, 1 = View × Projection2
    private int framesSinceCheck = RecheckFrames;

    public GameView(IGameGui gameGui, IObjectTable objects)
    {
        this.gameGui = gameGui;
        this.objects = objects;
    }

    /// <summary>Plain-language state for the diagnostics under Decorate.</summary>
    public string Status { get; private set; } = "Not started.";
    public string DepthInfo { get; private set; } = "–";
    public float LastMatchError { get; private set; } = float.NaN;

    /// <summary>Checks that missed the strict tolerance but were tolerated (movement between reads).</summary>
    public int SoftMisses { get; private set; }

    /// <summary>Frames not drawn because no camera matrix is confirmed.</summary>
    public long HiddenFrames { get; private set; }
    /// <summary>Frames where the camera position came from the game camera object instead of the view matrix.</summary>
    public long CameraFallbacks { get; private set; }

    /// <summary>When set, the names of the windows screens are hidden under are kept for diagnostics.</summary>
    public bool CollectMaskNames { get; set; }

    public IReadOnlyList<string> MaskNames => maskNames;

    /// <summary>Camera position used for the depth allowance vs. the game's own camera object, for diagnostics.</summary>
    public string CameraCheck { get; private set; } = "–";

    private static string Format(Vector3 v) => $"({v.X:0.0}, {v.Y:0.0}, {v.Z:0.0})";

    /// <summary>Occlusion by the game's depth buffer. Experimental: can be switched off under Decorate.</summary>
    public bool UseDepth { get; set; } = true;

    /// <summary>Hide screen pixels under game UI windows.</summary>
    public bool UseUiMask { get; set; } = true;

    public bool TryRead(out FrameView view)
    {
        view = default;
        var cameraManager = SceneCameraManager.Instance();
        var sceneCamera = cameraManager is null ? null : cameraManager->CurrentCamera;
        var camera = sceneCamera is null ? null : sceneCamera->RenderCamera;
        var device = Device.Instance();
        if (camera is null || device is null || device->Width == 0 || device->Height == 0)
        {
            Status = "No game camera (loading screen or title).";
            return false;
        }

        var viewport = new Vector2(device->Width, device->Height);
        Matrix4x4 viewMatrix = camera->ViewMatrix, projection1 = camera->ProjectionMatrix, projection2 = camera->ProjectionMatrix2;
        // Both the depth test and the camera position need the view's 4th column as (0,0,0,1) (A46, A51).
        var rigidView = ScreenMath.RigidView(viewMatrix);
        var candidates = new[] { rigidView * projection1, rigidView * projection2 };

        if (++framesSinceCheck >= RecheckFrames || candidate < 0)
        {
            framesSinceCheck = 0;
            candidate = PickProjection(candidates, viewport, rigidView);
        }
        if (candidate < 0)
        {
            Status = float.IsNaN(LastMatchError)
                ? "Waiting for the camera check."
                : $"Camera projection not recognised (closest {LastMatchError:0.0} px off). Screens are hidden rather than drawn in the wrong place.";
            HiddenFrames++;
            return false;
        }

        nint depthSrv = 0;
        var depthScale = Vector2.Zero;
        if (UseDepth)
        {
            var rtm = RenderTargetManager.Instance();
            var depth = rtm is null ? null : rtm->DepthStencil;
            if (depth is not null && depth->D3D11ShaderResourceView is not null && depth->ActualWidth > 0 && depth->ActualHeight > 0)
            {
                depthSrv = (nint)depth->D3D11ShaderResourceView;
                // Map back-buffer pixels to depth texels (the scene may render at a different resolution).
                depthScale = new Vector2(depth->ActualWidth / viewport.X, depth->ActualHeight / viewport.Y);
                DepthInfo = $"{depth->ActualWidth}×{depth->ActualHeight} (allocated {depth->AllocatedWidth}×{depth->AllocatedHeight}), " +
                            $"screen {viewport.X}×{viewport.Y}, rezo {rtm->GraphicsRezoScale:0.00}, {(camera->StandardZ ? "standard" : "reversed")} Z";
            }
            else
            {
                DepthInfo = "Depth buffer not available — screens draw without occlusion.";
            }
        }
        else
        {
            DepthInfo = "Off.";
        }

        // The view matrix's 4th column is not always (0,0,0,1) in game (seen in a housing ward: the full
        // inverse came out as infinities, which hid every screen). A view matrix is rotation +
        // translation, so invert just that; if it still disagrees with the game camera object, use that.
        Vector3 gameCamera = sceneCamera->Position;
        var fromView = Matrix4x4.Invert(rigidView, out var cameraToWorld) ? cameraToWorld.Translation : new Vector3(float.NaN);
        var viewUsable = float.IsFinite(fromView.X) && float.IsFinite(fromView.Y) && float.IsFinite(fromView.Z)
                         && Vector3.Distance(fromView, gameCamera) < 1f;
        var cameraPosition = viewUsable ? fromView : gameCamera;
        if (!viewUsable) CameraFallbacks++;
        if (CollectMaskNames)
            CameraCheck = $"from view matrix {Format(fromView)}, game camera {Format(gameCamera)} ({Vector3.Distance(fromView, gameCamera):0.00} apart); "
                + $"using {(viewUsable ? "view matrix" : "game camera")} (fallbacks {CameraFallbacks}); "
                + $"view column 4 ({viewMatrix.M14:0.###}, {viewMatrix.M24:0.###}, {viewMatrix.M34:0.###}, {viewMatrix.M44:0.###})";
        CollectUiMasks(viewport);
        view = new FrameView(candidates[candidate], viewport, depthSrv, depthScale, !camera->StandardZ,
            cameraPosition, masks);
        Status = $"Drawing (camera matrix {candidate + 1}; last check {LastMatchError:0.0} px off; {SoftMisses} small misses ignored while moving).";
        return true;
    }

    /// <summary>Compares each candidate with the game's WorldToScreen for a point at the player's chest.</summary>
    private int PickProjection(Matrix4x4[] candidates, Vector2 viewport, Matrix4x4 rigidView)
    {
        if (objects.LocalPlayer is not { } player) return candidate; // keep the last decision
        var probe = player.Position + new Vector3(0, 1.2f, 0);
        if (!gameGui.WorldToScreen(probe, out var expected, out var inView) || !inView)
        {
            // A172: in first person the character is never on screen, so the first check uses a point ahead of the
            // camera. Once a matrix is confirmed it is kept, as before.
            if (candidate >= 0) return candidate;
            var found = false;
            foreach (var ahead in ScreenMath.PointsAhead(rigidView))
            {
                if (!gameGui.WorldToScreen(ahead, out expected, out inView) || !inView) continue;
                probe = ahead;
                found = true;
                break;
            }
            if (!found) return candidate;
        }
        // A170: Dalamud answers in desktop pixels (it adds the game window's position); ours start at the window's corner.
        expected = ScreenMath.DesktopToWindow(expected, ImGuiHelpers.MainViewport.Pos);

        var best = -1;
        var bestError = float.MaxValue;
        for (var i = 0; i < candidates.Length; i++)
        {
            if (!ScreenMath.Project(probe, candidates[i], viewport, out var got, out _)) continue;
            var error = Vector2.Distance(got, expected);
            if (error < bestError) { bestError = error; best = i; }
        }
        LastMatchError = bestError == float.MaxValue ? float.NaN : bestError;
        if (bestError <= MatchTolerancePixels)
        {
            misses = 0;
            return best;
        }
        SoftMisses++;
        if (candidate < 0) return -1;
        // Already confirmed once. While the player or camera moves, the game's WorldToScreen and the render
        // camera can be a frame apart, so small misses are expected: keep drawing. Only give up when the
        // match is far off several checks in a row (a real change, e.g. a patch moved the matrices).
        if (bestError <= LostTolerancePixels) { misses = 0; return candidate; }
        if (++misses < MaxMisses) return candidate;
        misses = 0;
        return -1;
    }

    /// <summary>Rectangles (x0, y0, x1, y1 in pixels) of visible game UI windows; screens are not drawn under them.</summary>
    private void CollectUiMasks(Vector2 viewport)
    {
        masks.Clear();
        maskNames.Clear();
        if (!UseUiMask || gameGui.GameUiHidden) return;
        var manager = RaptureAtkUnitManager.Instance();
        if (manager is null) return;
        var list = &manager->AtkUnitManager.AllLoadedUnitsList;
        var screenArea = viewport.X * viewport.Y;
        var count = Math.Min((int)list->Count, list->Entries.Length);
        for (var i = 0; i < count && masks.Count < MaxMasks; i++)
        {
            var unit = list->Entries[i].Value;
            // Only real windows (with a window frame: character, map, inventory…). HUD pieces such as
            // hotbars or the party list have large, mostly transparent bounds and would punch holes.
            if (unit is null || !unit->IsVisible || unit->RootNode is null || unit->WindowNode is null || unit->Alpha == 0) continue;
            ushort w, h;
            unit->GetSize(&w, &h, true);
            if (w == 0 || h == 0) continue;
            // Full-screen layers (nameplates, screen effects) would hide everything: skip them.
            if (w * (float)h > screenArea * 0.5f) continue;
            float x = unit->X, y = unit->Y;
            masks.Add(new Vector4(x, y, x + w, y + h));
            if (CollectMaskNames) maskNames.Add(unit->NameString);
        }
    }
}
