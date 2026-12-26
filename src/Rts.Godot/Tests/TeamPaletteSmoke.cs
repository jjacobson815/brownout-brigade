using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using System.Collections;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Real scene material overrides, local visibility, health length, menu/pause setting and actual screenshots.</summary>
public partial class TeamPaletteSmoke : Node
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        GD.Print($"PASS {label}");
    }
    public override void _Ready() => CallDeferred(nameof(Run));
    private async Task Frames(int n = 2)
    {
        for (int i = 0; i < n; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
    private async Task<T> Scene<T>() where T : Node
    {
        for (int i = 0; i < 180; i++)
        {
            if (GetTree().CurrentScene is T scene) { await Frames(3); return scene; }
            await Frames(1);
        }
        throw new InvalidOperationException($"Missing actual scene {typeof(T).Name}");
    }
    private static void VerifyMaterial(Node3D model, Color color, string label)
    {
        int matches = 0;
        foreach (var part in ModelLibrary.Meshes(model))
        {
            for (int n = 0; n < part.Mesh.GetSurfaceCount(); n++)
            {
                string source = part.Mesh.SurfaceGetMaterial(n)?.ResourceName ?? "";
                if (source is not ("Team" or "TeamDark")) continue;
                var tinted = part.GetSurfaceOverrideMaterial(n) as BaseMaterial3D;
                Color expected = source == "Team" ? color : color.Darkened(.4f);
                Check(tinted is not null && tinted.AlbedoColor.IsEqualApprox(expected), $"{label} {source} correct material override");
                matches++;
            }
        }
        Check(matches > 0, label + " real model has team surfaces");
    }
    private async Task Capture(string tag, Vector2I size)
    {
        string? folder = System.Environment.GetEnvironmentVariable("BB_D24_SCREENSHOTS");
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var image = GetViewport().GetTexture().GetImage();
        Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"actual {tag} {size}");
        Check(image.SavePng(Path.Combine(folder, $"{tag}-{size.X}x{size.Y}.png")) == Error.Ok, $"saved {tag}");
    }
    private static void Choose(OptionButton button, TeamPalette palette)
    {
        button.Select((int)palette);
        button.EmitSignal(OptionButton.SignalName.ItemSelected, (long)palette);
    }

    private async Task RunAtSize(Vector2I size)
    {
        if (DisplayServer.GetName() != "headless") GetWindow().Size = size;
        TeamPalettePreferences.Save(TeamPalette.Standard);
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
        var menu = await Scene<StartScreen>();
        ((Button)menu.FindChild("Settings", true, false)!).EmitSignal(Button.SignalName.Pressed);
        var startSettings = (SettingsPage)menu.FindChild("SettingsPage", true, false)!;
        await Frames();
        Check(startSettings.Visible, "start Settings open");
        var select = (OptionButton)menu.FindChild("TeamPalette", true, false)!;
        var legend = (Label)menu.FindChild("TeamPaletteLegend", true, false)!;
        Check(select.ItemCount == 3 && select.Selected == (int)TeamPalette.Standard, "start menu three modes, remembered standard");
        Choose(select, TeamPalette.SkyOrange);
        await Frames(3);
        Check(legend.Text.Contains("Sky blue / you") && legend.Text.Contains("Orange / opponent") && legend.Text.Contains("diamond"),
            "start menu legend updates with shape and named colors");
        Check(TeamPalettePreferences.Load() == TeamPalette.SkyOrange, "menu selection persisted");
        if (DisplayServer.GetName() != "headless")
        {
            Check(GetViewport().GetVisibleRect().Encloses(select.GetGlobalRect()) &&
                GetViewport().GetVisibleRect().Encloses(((Control)startSettings.FindChild("SettingsPanel", true, false)!).GetGlobalRect()),
                "start Settings palette fits actual size");
        }
        await Capture("settings-palette", size);
        startSettings.Close();
        await Frames();
        Check(!startSettings.Visible && ((Button)menu.FindChild("Settings", true, false)!).HasFocus(), "start settings closes with focus restored");
        await Capture("start-palette", size);
        // Fix seed for visual comparison while using the real launch path.
        SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
        var sim = await Scene<SimDriver>();
        sim.SetProcess(false);
        sim.Audio.SetPaused(true);
        Check(sim.Palette == TeamPalette.SkyOrange, "new actual match reads menu choice");
        var world = (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(sim)!;
        var enemy = world.SpawnUnitDirect(2, "heavy_tank", new Int2(18, 18));
        var enemyBuilding = world.SpawnBuildingDirect(2, "power_plant", new Int2(19, 15));
        var hidden = world.SpawnUnitDirect(2, "heavy_tank", new Int2(56, 56));
        var snapshotField = typeof(SimDriver).GetField("_snapshot", Private)!;
        var view = world.CreateSnapshotForPlayer(1);
        Check(view.Units.Any(u => u.Id == enemy.Id) && view.Buildings.Any(b => b.Id == enemyBuilding.Id) &&
            view.Units.All(u => u.Id != hidden.Id), "actual viewer sees enemy fixture but not hidden enemy");
        var own = view.Units.First(u => u.OwnerId == 1 && u.DefId == "heavy_tank");
        // Explicit view fixture to compare full and low health lengths; does not mutate authoritative HP.
        view = view with { Units = view.Units.Select(u => u.Id == enemy.Id ? u with { Hp = u.MaxHp / 5 } : u).ToArray() };
        snapshotField.SetValue(sim, view);
        sim._Process(0);
        var camera = sim.GetNode<OrthoCamera>("Camera3D");
        camera.SetProcess(false);
        camera.FocusOnWorldPosition(new Vector3(16.5f, 0, 16.5f), setAsHome: false);
        camera.Size = 22;
        var unitViews = (IDictionary)typeof(SimDriver).GetField("_unitViews", Private)!.GetValue(sim)!;
        var buildingViews = (IDictionary)typeof(SimDriver).GetField("_buildingVisuals", Private)!.GetValue(sim)!;
        var ours = (UnitView)unitViews[own.Id]!;
        var theirs = (UnitView)unitViews[enemy.Id]!;
        Node3D enemyModel = (Node3D)buildingViews[enemyBuilding.Id]!.GetType().GetProperty("Model")!.GetValue(buildingViews[enemyBuilding.Id])!;
        var ownBar = ours.Root.GetNode<MeshInstance3D>("Bars/HpFill");
        var enemyBar = theirs.Root.GetNode<MeshInstance3D>("Bars/HpFill");
        var ownModelId = ours.Model.GetInstanceId();
        var enemyModelId = theirs.Model.GetInstanceId();
        ulong hash = world.ComputeStateHash();
        foreach (var palette in Enum.GetValues<TeamPalette>())
        {
            var pause = sim.GetNode<PauseOverlay>("PauseOverlay");
            pause.Open();
            ((Button)pause.FindChild("Settings", true, false)!).EmitSignal(Button.SignalName.Pressed);
            var settings = (SettingsPage)pause.FindChild("SettingsPage", true, false)!;
            await Frames();
            var selector = (OptionButton)pause.FindChild("TeamPalette", true, false)!;
            Check(selector.Selected == (int)sim.Palette, "pause menu shows current palette");
            Choose(selector, palette);
            await Frames();
            Check(sim.Palette == palette && TeamPalettePreferences.Load() == palette, palette + " pause selection applied and remembered");
            if (DisplayServer.GetName() != "headless")
            {
                Check(GetViewport().GetVisibleRect().Encloses(selector.GetGlobalRect()) &&
                    GetViewport().GetVisibleRect().Encloses(((Control)settings.FindChild("SettingsPanel", true, false)!).GetGlobalRect()), "pause Settings fits actual size");
            }
            if (palette == TeamPalette.YellowBlue) await Capture("pause-palette", size);
            settings.Close();
            Check(GetTree().Paused && ((Button)pause.FindChild("Settings", true, false)!).HasFocus(), "Settings close returns to pause");
            ((Button)pause.FindChild("Resume", true, false)!).EmitSignal(Button.SignalName.Pressed);
            await Frames();
            Check(!GetTree().Paused, "resume after changing palette");
            VerifyMaterial(ours.Model, TeamPalettePreferences.ModelColor(palette, true), "own tank");
            VerifyMaterial(theirs.Model, TeamPalettePreferences.ModelColor(palette, false), "enemy tank");
            VerifyMaterial(enemyModel, TeamPalettePreferences.ModelColor(palette, false), "enemy building");
            Check(ours.Model.GetInstanceId() == ownModelId && theirs.Model.GetInstanceId() == enemyModelId,
                "palette changes material, never replaces actual models");
            Check(Mathf.IsEqualApprox(ownBar.Scale.X, 1f) && Mathf.Abs(enemyBar.Scale.X - .2f) < .01f,
                "health proportion readable without color");
            if (palette != TeamPalette.Standard)
            {
                var a = (StandardMaterial3D)ownBar.MaterialOverride!;
                var b = (StandardMaterial3D)enemyBar.MaterialOverride!;
                Check(a.AlbedoColor.IsEqualApprox(b.AlbedoColor), "alternate health uses one bright fill; length encodes health");
            }
            var minimap = sim.FindChild("Minimap", true, false) as Minimap;
            Check(minimap is not null && minimap.TooltipText.Contains("diamond"), "minimap shape legend");
            Check(Minimap.VisibleUnits(view).All(u => u.Id != hidden.Id), "hidden enemy stays off minimap in every palette");
            sim.GetNode<FogOverlay>("FogOverlay").Advance(view.Visibility!, 1f);
            await Frames();
            await Capture(palette.ToString(), size);
            Check(world.ComputeStateHash() == hash, "palette changes leave authoritative state hash unchanged");
        }
        sim.OpenPauseMenu();
        var overlay = sim.GetNode<PauseOverlay>("PauseOverlay");
        ((Button)overlay.FindChild("Restart", true, false)!).EmitSignal(Button.SignalName.Pressed);
        for (int i = 0; i < 180 && ReferenceEquals(GetTree().CurrentScene, sim); i++) await Frames(1);
        var next = await Scene<SimDriver>();
        next.SetProcess(false);
        Check(!ReferenceEquals(next, sim) && next.Palette == TeamPalette.YellowBlue, "fresh restart recalls palette");
        next.OpenPauseMenu();
        ((Button)next.GetNode<PauseOverlay>("PauseOverlay").FindChild("ChangeMap", true, false)!).EmitSignal(Button.SignalName.Pressed);
        var returned = await Scene<StartScreen>();
        ((Button)returned.FindChild("Settings", true, false)!).EmitSignal(Button.SignalName.Pressed);
        await Frames();
        var option = (OptionButton)returned.FindChild("TeamPalette", true, false)!;
        Check(option.Selected == (int)TeamPalette.YellowBlue, "return to start menu recalls chosen palette");
    }

    private async void Run()
    {
        string settings = ProjectSettings.GlobalizePath("user://settings.cfg");
        byte[]? original = File.Exists(settings) ? File.ReadAllBytes(settings) : null;
        try
        {
            ProcessMode = ProcessModeEnum.Always;
            var tree = GetTree();
            tree.CurrentScene = null;
            foreach (var size in new[] { new Vector2I(1280,720), new Vector2I(1920,1080) })
                await RunAtSize(size);
            var current = tree.CurrentScene ?? throw new InvalidOperationException("Final menu missing");
            tree.CurrentScene = null;
            current.QueueFree();
            await Frames();
            await SmokeSceneCleanup.Finish(this);
            GD.Print("BB-D24 TEAM PALETTE SMOKE OK");
            tree.Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D24 SMOKE FAILED: {e}");
            GetTree().Paused = false;
            GetTree().Quit(1);
        }
        finally
        {
            if (original is null) { if (File.Exists(settings)) File.Delete(settings); }
            else File.WriteAllBytes(settings, original);
        }
    }
}
