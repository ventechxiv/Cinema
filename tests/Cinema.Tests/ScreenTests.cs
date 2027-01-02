using System.Numerics;
using Cinema.Shared.Screens;

namespace Cinema.Tests;

public class ScreenMathTests
{
    private const float Eps = 1e-4f;

    private static void Near(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < Eps, $"expected {expected}, got {actual}");

    private static ScreenPlacement At(Vector3 p, float yaw = 0, float pitch = 0, float roll = 0, float width = 2) =>
        new(Guid.NewGuid(), "s", p, yaw, pitch, roll, width, true);

    [Fact]
    public void Corners_follow_width_and_aspect_in_TL_TR_BR_BL_order()
    {
        var c = ScreenMath.Corners(At(new Vector3(10, 5, 0)), aspect: 2f); // 2 wide, 1 high
        Near(new Vector3(9, 5.5f, 0), c[0]);
        Near(new Vector3(11, 5.5f, 0), c[1]);
        Near(new Vector3(11, 4.5f, 0), c[2]);
        Near(new Vector3(9, 4.5f, 0), c[3]);
    }

    [Fact]
    public void Bad_aspect_falls_back_to_16_by_9()
    {
        var c = ScreenMath.Corners(At(Vector3.Zero, width: 1.6f), float.NaN);
        Assert.Equal(0.9f, c[0].Y - c[3].Y, 3);
    }

    [Fact]
    public void Yaw_turns_the_front_about_the_vertical_axis()
    {
        Near(Vector3.UnitZ, ScreenMath.Normal(At(Vector3.Zero)));
        Near(Vector3.UnitX, ScreenMath.Normal(At(Vector3.Zero, yaw: 90)));
        Near(-Vector3.UnitZ, ScreenMath.Normal(At(Vector3.Zero, yaw: 180)));
    }

    [Fact]
    public void Screen_placed_in_front_of_a_character_faces_them()
    {
        var s = ScreenMath.InFrontOf(Vector3.Zero, 0, 3, 3, "a");
        Near(new Vector3(0, 1.6f, 3), s.Position);
        Near(-Vector3.UnitZ, ScreenMath.Normal(s));

        var east = ScreenMath.InFrontOf(new Vector3(100, 0, 50), MathF.PI / 2, 4, 3, "b");
        Near(new Vector3(104, 1.6f, 50), east.Position);
        Near(-Vector3.UnitX, ScreenMath.Normal(east));
    }

    [Fact]
    public void MoveForward_follows_the_facing_direction()
    {
        Near(new Vector3(0.5f, 0, 0), ScreenMath.MoveForward(At(Vector3.Zero, yaw: 90), 0.5f).Position);
        Near(new Vector3(0, 0, 0.05f), ScreenMath.MoveForward(At(new Vector3(0, 0, 0.1f), yaw: 180), 0.05f).Position);
    }

    [Fact]
    public void YawToward_same_spot_is_zero() => Assert.Equal(0, ScreenMath.YawToward(Vector3.One, Vector3.One));

    [Theory]
    [InlineData(190f, -170f)]
    [InlineData(-180f, 180f)]
    [InlineData(360f, 0f)]
    [InlineData(-725f, -5f)]
    [InlineData(float.NaN, 0f)]
    [InlineData(float.PositiveInfinity, 0f)]
    public void NormalizeAngle_wraps_into_plus_minus_180(float input, float expected) =>
        Assert.Equal(expected, ScreenMath.NormalizeAngle(input), 3);

    [Fact]
    public void Snap_rounds_to_step_and_ignores_zero_step()
    {
        Assert.Equal(0.25f, ScreenMath.Snap(0.37f, 0.25f), 5);
        Assert.Equal(0.5f, ScreenMath.Snap(0.38f, 0.25f), 5);
        Assert.Equal(0.37f, ScreenMath.Snap(0.37f, 0f), 5);
        Assert.Equal(30f, ScreenMath.Snap(37f, 15f), 5);
    }

    [Fact]
    public void Sanitize_repairs_corrupt_values()
    {
        var bad = new ScreenPlacement(Guid.Empty, "  ", new Vector3(float.NaN, 1e9f, -1e9f), 540, 120, float.NaN, float.NaN, true);
        var s = ScreenMath.Sanitize(bad);
        Assert.NotEqual(Guid.Empty, s.Id);
        Assert.Equal("Screen", s.Name);
        Assert.Equal(new Vector3(0, ScreenLimits.MaxCoordinate, -ScreenLimits.MaxCoordinate), s.Position);
        Assert.Equal(180f, s.Yaw, 3);
        Assert.Equal(90f, s.Pitch, 3);
        Assert.Equal(0f, s.Roll);
        Assert.Equal(3f, s.Width);

        Assert.Equal(ScreenLimits.MaxWidth, ScreenMath.Sanitize(bad with { Width = 1000 }).Width);
        Assert.Equal(ScreenLimits.MinWidth, ScreenMath.Sanitize(bad with { Width = -1 }).Width);
        Assert.Equal(ScreenLimits.MaxNameLength, ScreenMath.Sanitize(bad with { Name = new string('x', 100) }).Name.Length);
    }

    [Fact]
    public void Project_maps_ndc_to_pixels_with_y_down()
    {
        Assert.True(ScreenMath.Project(new Vector3(0, 0, 0.5f), Matrix4x4.Identity, new Vector2(200, 100), out var center, out var depth));
        Assert.Equal(new Vector2(100, 50), center);
        Assert.Equal(0.5f, depth, 5);
        Assert.True(ScreenMath.Project(new Vector3(1, 1, 0), Matrix4x4.Identity, new Vector2(200, 100), out var topRight, out _));
        Assert.Equal(new Vector2(200, 0), topRight);
    }

    [Fact]
    public void Project_rejects_points_behind_the_camera()
    {
        // Right-handed perspective: the camera looks down -Z.
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(1f, 1f, 0.1f, 100f);
        Assert.True(ScreenMath.Project(new Vector3(0, 0, -5), proj, new Vector2(100, 100), out var p, out _));
        Assert.True(Vector2.Distance(new Vector2(50, 50), p) < 1e-3f);
        Assert.False(ScreenMath.Project(new Vector3(0, 0, 5), proj, new Vector2(100, 100), out _, out _));
    }

    [Fact]
    public void The_camera_check_matches_when_the_game_window_is_not_at_the_desktop_corner()
    {
        // A170: in windowed mode Dalamud's WorldToScreen includes the window's position.
        var window = new Vector2(310, 145);
        var viewport = new Vector2(1600, 900);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(1f, 16f / 9f, 0.1f, 100f);
        Assert.True(ScreenMath.Project(new Vector3(1, 0.5f, -5), proj, viewport, out var ours, out _));
        var fromDalamud = ours + window;
        Assert.True(Vector2.Distance(ours, fromDalamud) > 60f); // what hid every screen
        Assert.True(Vector2.Distance(ours, ScreenMath.DesktopToWindow(fromDalamud, window)) < 1e-2f);
        Assert.Equal(ours, ScreenMath.DesktopToWindow(ours, Vector2.Zero)); // borderless: nothing changes
    }

    [Fact]
    public void The_camera_check_has_a_point_in_view_without_the_character()
    {
        // A172: first person. One point is in front whichever way the camera looks, and it is not the centre,
        // where every projection agrees.
        var viewport = new Vector2(1920, 1080);
        var view = Matrix4x4.CreateLookAt(new Vector3(6, 3, 8), new Vector3(-20, 1, 4), Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(1f, 16f / 9f, 0.1f, 100f);
        var other = Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 16f / 9f, 0.1f, 100f);
        var mirrored = view * Matrix4x4.CreateScale(1, 1, -1); // looks along +Z instead
        var flipped = Matrix4x4.CreateScale(1, 1, -1) * proj;
        foreach (var (v, p) in new[] { (view, proj), (mirrored, flipped) })
        {
            var seen = ScreenMath.PointsAhead(v).Where(x => ScreenMath.Project(x, v * p, viewport, out _, out _)).ToArray();
            var point = Assert.Single(seen);
            ScreenMath.Project(point, v * p, viewport, out var px, out _);
            Assert.InRange(px.X, 0, viewport.X);
            Assert.InRange(px.Y, 0, viewport.Y);
            Assert.True(Vector2.Distance(px, viewport / 2) > 100);
        }
        var ahead = ScreenMath.PointsAhead(view)[0];
        ScreenMath.Project(ahead, view * proj, viewport, out var right, out _);
        ScreenMath.Project(ahead, view * other, viewport, out var wrong, out _);
        Assert.True(Vector2.Distance(right, wrong) > 3f); // a wrong projection is still refused
        Assert.Empty(ScreenMath.PointsAhead(new Matrix4x4()));
    }

    [Fact]
    public void RigidView_restores_depth_when_the_view_column_is_zero()
    {
        // Reversed-Z perspective (near → 1, far → 0), like the game's.
        var flipZ = Matrix4x4.Identity;
        flipZ.M33 = -1; flipZ.M43 = 1; // z' = w - z
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(1f, 16f / 9f, 0.1f, 100f) * flipZ;
        var view = Matrix4x4.CreateLookAt(new Vector3(6, 3, 8), new Vector3(0, 1, 0), Vector3.UnitY);
        var broken = view;
        broken.M44 = 0; // what the game sometimes hands back (A51)
        var point = new Vector3(1, 1.5f, 1);
        var viewport = new Vector2(1920, 1080);

        Assert.True(ScreenMath.Project(point, view * proj, viewport, out var good, out var goodDepth));
        Assert.True(ScreenMath.Project(point, broken * proj, viewport, out var bad, out var badDepth));
        Assert.True(Vector2.Distance(good, bad) < 1e-2f);          // pixels agree, so the camera check passes...
        Assert.True(MathF.Abs(goodDepth - badDepth) > 1e-3f);      // ...but the depth is wrong

        Assert.True(ScreenMath.Project(point, ScreenMath.RigidView(broken) * proj, viewport, out var fixedPx, out var fixedDepth));
        Assert.True(Vector2.Distance(good, fixedPx) < 1e-3f);
        Assert.Equal(goodDepth, fixedDepth, 5);
        Assert.Equal(view, ScreenMath.RigidView(view));
    }
}

public class ScreenLayoutTests
{
    private static ScreenPlacement New(string name = "s") => ScreenPlacement.Create(name, new Vector3(1, 2, 3), 0, 3);

    [Fact]
    public void Add_undo_redo()
    {
        var layout = new ScreenLayout("zone:t1");
        var changes = 0;
        layout.Changed += () => changes++;
        Assert.True(layout.Add(New()));
        Assert.Single(layout.Screens);
        layout.Undo();
        Assert.Empty(layout.Screens);
        Assert.True(layout.CanRedo);
        layout.Redo();
        Assert.Single(layout.Screens);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void Screens_per_location_are_capped()
    {
        var layout = new ScreenLayout("zone:t1");
        for (var i = 0; i < ScreenLimits.MaxScreensPerLocation; i++) Assert.True(layout.Add(New()));
        Assert.False(layout.CanAdd);
        Assert.False(layout.Add(New()));
        Assert.Equal(ScreenLimits.MaxScreensPerLocation, layout.Screens.Count);
    }

    [Fact]
    public void A_drag_is_one_undo_step()
    {
        var s = New();
        var layout = new ScreenLayout("zone:t1", [s]);
        layout.Checkpoint();
        for (var i = 1; i <= 10; i++) layout.SetLive(s with { Width = 3 + i });
        Assert.Equal(13f, layout.Screens[0].Width);
        layout.Undo();
        Assert.Equal(3f, layout.Screens[0].Width);
        Assert.False(layout.CanUndo);
    }

    [Fact]
    public void A_new_edit_clears_redo()
    {
        var s = New();
        var layout = new ScreenLayout("zone:t1", [s]);
        layout.Update(s with { Width = 5 });
        layout.Undo();
        Assert.True(layout.CanRedo);
        layout.Update(s with { Width = 6 });
        Assert.False(layout.CanRedo);
    }

    [Fact]
    public void Remove_and_undo_brings_the_screen_back()
    {
        var s = New();
        var layout = new ScreenLayout("zone:t1", [s]);
        layout.Remove(s.Id);
        Assert.Empty(layout.Screens);
        layout.Undo();
        Assert.Equal(s.Id, Assert.Single(layout.Screens).Id);
    }

    [Fact]
    public void Undo_history_is_bounded_and_keeps_the_newest_steps()
    {
        var s = New();
        var layout = new ScreenLayout("zone:t1", [s]);
        for (var i = 1; i <= ScreenLimits.UndoDepth + 10; i++) layout.Update(s with { Width = i % 30 + 1 });
        var undos = 0;
        while (layout.CanUndo) { layout.Undo(); undos++; }
        Assert.Equal(ScreenLimits.UndoDepth, undos);
        // The oldest reachable state is the one after the first 10 edits.
        Assert.Equal(10 % 30 + 1, layout.Screens[0].Width);
    }

    [Fact]
    public void Loaded_screens_are_sanitized_and_capped()
    {
        var bad = New() with { Width = float.NaN };
        var many = Enumerable.Range(0, 20).Select(_ => bad).ToList();
        var layout = new ScreenLayout("zone:t1", many);
        Assert.Equal(ScreenLimits.MaxScreensPerLocation, layout.Screens.Count);
        Assert.All(layout.Screens, s => Assert.Equal(3f, s.Width));
    }
}

public class ScreenStorageTests
{
    [Fact]
    public void Zone_keys_ignore_world_and_housing_keys_include_every_part()
    {
        Assert.Equal(new GameLocation(132, 40, false, 0, 0, 0, 0).Key, new GameLocation(132, 73, false, 0, 0, 0, 0).Key);
        var house = new GameLocation(282, 40, true, 1, 5, 10, 0);
        Assert.NotEqual(house.Key, (house with { Plot = 11 }).Key);
        Assert.NotEqual(house.Key, (house with { World = 41 }).Key);
        Assert.NotEqual(house.Key, (house with { Room = 2 }).Key);
        Assert.NotEqual(house.Key, (house with { Ward = 6 }).Key);
        Assert.NotEqual(house.Key, (house with { Division = 2 }).Key);
        Assert.False(new GameLocation(0, 0, false, 0, 0, 0, 0).IsValid);
    }

    [Fact]
    public void Round_trip_through_storage()
    {
        var store = new Dictionary<string, List<StoredScreen>>();
        var s = new ScreenPlacement(Guid.NewGuid(), "TV", new Vector3(1, 2, 3), 10, 20, 30, 4, false);
        Assert.True(ScreenStore.Save(store, "k", [s]));
        Assert.Equal(s, Assert.Single(ScreenStore.Load(store, "k")));
        Assert.Empty(ScreenStore.Load(store, "missing"));
    }

    [Fact]
    public void Saving_no_screens_forgets_the_location()
    {
        var store = new Dictionary<string, List<StoredScreen>>();
        ScreenStore.Save(store, "k", [ScreenPlacement.Create("a", Vector3.Zero, 0, 3)]);
        ScreenStore.Save(store, "k", []);
        Assert.Empty(store);
    }

    [Fact]
    public void New_locations_are_refused_when_full_and_old_ones_are_never_dropped()
    {
        var store = new Dictionary<string, List<StoredScreen>>();
        var one = new[] { ScreenPlacement.Create("a", Vector3.Zero, 0, 3) };
        for (var i = 0; i < ScreenLimits.MaxLocations; i++) Assert.True(ScreenStore.Save(store, $"k{i}", one));
        Assert.False(ScreenStore.CanStore(store, "new"));
        Assert.False(ScreenStore.Save(store, "new", one));
        Assert.Equal(ScreenLimits.MaxLocations, store.Count);
        Assert.Contains("k0", store.Keys);
        Assert.True(ScreenStore.Save(store, "k0", one)); // existing places can still be edited
    }

    [Fact]
    public void Corrupt_stored_entries_are_repaired_or_skipped()
    {
        var store = new Dictionary<string, List<StoredScreen>>
        {
            ["k"] = [null!, new StoredScreen { Name = null!, X = float.NaN, Width = float.PositiveInfinity }],
        };
        var s = Assert.Single(ScreenStore.Load(store, "k"));
        Assert.Equal("Screen", s.Name);
        Assert.Equal(0f, s.Position.X);
        Assert.Equal(3f, s.Width);
        Assert.NotEqual(Guid.Empty, s.Id);
    }
}
