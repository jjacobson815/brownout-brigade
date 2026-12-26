using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Vision;
using System.Collections;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Fixed observed tick and matched effect ages; actual unit view movement, local visibility and pause setting.</summary>
public partial class CombatEffectsSmoke : Node
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private bool _baseline;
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
    private static ParticleLayer Layer(BattleEffects f, string name) => f.GetNode<ParticleLayer>(name);
    private static int Count(ParticleLayer layer) => (int)typeof(ParticleLayer).GetField("_count", Private)!.GetValue(layer)!;
    private static Particle[] Items(ParticleLayer layer) => (Particle[])typeof(ParticleLayer).GetField("_particles", Private)!.GetValue(layer)!;
    private static IList Lights(BattleEffects f) => (IList)typeof(BattleEffects).GetField("_lights", Private)!.GetValue(f)!;
    private static OmniLight3D Light(object value) => (OmniLight3D)value.GetType().GetProperty("Node")!.GetValue(value)!;
    private static void Advance(BattleEffects f, int n, float dt)
    {
        for (int i = 0; i < n; i++) f.Advance(dt);
    }
    private async Task Capture(string tag, Vector2I size)
    {
        string? folder = System.Environment.GetEnvironmentVariable("BB_D17_SCREENSHOTS");
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var image = GetViewport().GetTexture().GetImage();
        Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"actual {tag} {size}");
        Check(image.SavePng(Path.Combine(folder, $"{(_baseline ? "before" : "after")}-{tag}-{size.X}x{size.Y}.png")) == Error.Ok, $"saved {tag}");
    }
    private void Dust(BattleEffects f, Vector3 at, Vector3 back)
    {
        var method = typeof(BattleEffects).GetMethod("TrackDust")!;
        method.Invoke(f, _baseline ? [at] : [at, back]);
    }
    private void Bomb(BattleEffects f, Vector3 at, float radius)
    {
        var method = typeof(BattleEffects).GetMethod(_baseline ? "BombExplosion" : "BomberExplosion")!;
        method.Invoke(f, [at, radius]);
    }
    private static void SetView(BattleEffects f, SimSnapshot view) => f.SetViewerSnapshot(view);

    private async Task RunSize(Vector2I size)
    {
        if (DisplayServer.GetName() != "headless") GetWindow().Size = size;
        GD.Seed(2026);
        SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
        var sim = GD.Load<PackedScene>(SkirmishLaunch.MatchScene).Instantiate<SimDriver>();
        GetTree().Root.AddChild(sim);
        sim.SetProcess(false);
        sim.Audio.SetPaused(true);
        var cam = sim.GetNode<OrthoCamera>("Camera3D");
        cam.SetProcess(false);
        cam.FocusOnWorldPosition(new Vector3(15.5f, 0, 17.5f), setAsHome: false);
        cam.Size = 12;
        var f = sim.GetNode<BattleEffects>("BattleEffects");
        var view = sim.CurrentSnapshot;
        var world = (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(sim)!;
        ulong hash = world.ComputeStateHash();
        var unit = view.Units.Single(u => u.OwnerId == 1 && u.DefId == "heavy_tank");
        var unitView = ((IDictionary)typeof(SimDriver).GetField("_unitViews", Private)!.GetValue(sim)!)[unit.Id] as UnitView
            ?? throw new InvalidOperationException("actual heavy tank visual missing");
        var tank = new Vector3(unit.Pos.X / (float)view.MilliPerTile, 0, unit.Pos.Y / (float)view.MilliPerTile);
        var at = tank + new Vector3(1.1f, 0, 1.6f);
        Check(view.Visibility!.GetState(new Int2((int)at.X, (int)at.Z)) == VisibilityState.Visible, "fixture source visible");
        SetView(f, view);
        ParticleLayer tracks = _baseline ? null! : Layer(f, "Tracks");
        ParticleLayer dust = _baseline ? null! : Layer(f, "VehicleDust");
        // The real UnitView must emit for moving, not stationary, vehicle snapshots.
        var stopped = unit with { PrevPos = unit.Pos };
        unitView.Update(stopped, view.MilliPerTile, 1, .1f, false, f);
        if (!_baseline) Check(Count(tracks!) == 0 && Count(dust!) == 0, "stationary vehicle leaves no tracks/dust");
        for (int i = 1; i <= 10; i++)
        {
            var pos = unit.Pos + new MilliPos(i * 100, 0);
            var moved = unit with { PrevPos = pos - new MilliPos(100, 0), Pos = pos };
            unitView.Update(moved, view.MilliPerTile, 1, .1f, false, f);
            f.Advance(.1f);
        }
        if (!_baseline)
        {
            Check(Count(tracks!) == 20 && Count(dust!) > 0, "actual moving UnitView emits paired tracks and dust");
            Check(Items(tracks!)[0].StartColor.A > Items(tracks!)[0].EndColor.A, "tracks have fading alpha");
        }
        else Check(f.GetNodeOrNull("Tracks") is null && f.GetNodeOrNull("VehicleDust") is null, "baseline has no separate track/dust layer");
        sim.GetNode<FogOverlay>("FogOverlay").Advance(view.Visibility!, 1f);
        await Frames();
        await Capture("moving-vehicle", size);

        // Direct effect calls isolate visual timing at the same observed tick.
        f.FireBullets(at + Vector3.Up * .55f, at + Vector3.Forward * 2);
        f.Advance(0f);
        if (!_baseline) Check(Lights(f).Count > 0 && Lights(f).Cast<object>().Any(x => Light(x).Visible), "rifle flash emits light");
        await Capture("muzzle", size);
        Advance(f, 5, .1f);
        Check(!Lights(f).Cast<object>().Any(x => Light(x).Visible), "short rifle light expires");
        int ringBefore = Count(Layer(f, "Rings"));
        int fireBefore = Count(Layer(f, "Fire")), smokeBefore = Count(Layer(f, "Smoke"));
        Bomb(f, at, 1.1f);
        Check(Count(Layer(f, "Fire")) - fireBefore == (_baseline ? 23 : 24) &&
              Count(Layer(f, "Smoke")) - smokeBefore == (_baseline ? 23 : 24),
              _baseline ? "baseline bomb plume counts" : "bomber adds vertical fire and smoke plumes");
        f.Advance(0f);
        Check(Count(Layer(f, "Rings")) == ringBefore + 1, "single existing bomb radius ring retained");
        await Capture("bomber", size);
        Advance(f, 7, .1f);
        await Capture("late-blast", size);

        if (!_baseline)
        {
            var fog = view with { Visibility = new VisibilitySnapshot(view.MapWidth, view.MapHeight,
                Enumerable.Repeat(VisibilityState.Explored, view.MapWidth * view.MapHeight).ToArray()) };
            SetView(f, fog);
            int hiddenTrack = Count(tracks!), hiddenDust = Count(dust!);
            Dust(f, at, Vector3.Back);
            f.FireBullets(at, at + Vector3.Forward);
            f.Advance(0);
            Check(Count(tracks!) == hiddenTrack && Count(dust!) == hiddenDust, "hidden source adds no track/dust");
            Check(tracks!.Multimesh.VisibleInstanceCount == 0 && dust!.Multimesh.VisibleInstanceCount == 0 &&
                Lights(f).Cast<object>().All(x => !Light(x).Visible), "no tracks/dust/light in explored fog");
            SetView(f, fog with { ViewerPlayerId = null });
            f.Advance(0);
            Check(tracks.Multimesh.VisibleInstanceCount == 0 && dust.Multimesh.VisibleInstanceCount == 0, "unfiltered view fails closed");
            SetView(f, view);
            Advance(f, 85, .1f);
            Check(Count(tracks) == 0 && Count(dust) == 0, "tracks and dust age out");

            // Exercise actual production emitters at pool limits with distinguishable origins.
            for (int i = 0; i < 321; i++)
                Dust(f, at + Vector3.Right * (i * .001f), Vector3.Back);
            Check(Count(tracks) == 320 && Mathf.IsEqualApprox(Items(tracks)[0].Position.X, at.X + .001f),
                "track pool cap320 evicts oldest");
            Check(Count(dust) == 240, "dust pool cap240");
            var lastDust = Items(dust)[239];
            Dust(f, at, Vector3.Back);
            Check(Count(dust) == 240 && Items(dust)[238].Position == lastDust.Position, "dust pool evicts oldest");
            Advance(f, 20, .1f);
            for (int i = 0; i < 11; i++)
                f.FireShell(at + Vector3.Right * i * .01f, at + Vector3.Forward * 2, .5f);
            Check(Lights(f).Count == 10 && Mathf.IsEqualApprox(Light(Lights(f)[0]!).Position.X, at.X + .01f),
                "light cap10 recycles oldest active flash");

            var pause = sim.GetNode<PauseOverlay>("PauseOverlay");
            pause.Open();
            ((Button)pause.FindChild("Settings", true, false)!).EmitSignal(Button.SignalName.Pressed);
            var toggle = (CheckButton)pause.FindChild("ReducedEffects", true, false)!;
            await Frames();
            if (DisplayServer.GetName() != "headless") Check(toggle.GetGlobalRect().End.Y <= size.Y, "reduced effects control fits Settings");
            toggle.ButtonPressed = true;
            Check(sim.GetType().GetProperty("ReducedEffects")!.GetValue(sim) is true &&
                Count(tracks) == 0 && Count(dust) == 0 && Lights(f).Cast<object>().All(x => !Light(x).Visible),
                "actual pause control clears optional particles/lights");
            using var saved = new ConfigFile();
            Check(saved.Load("user://settings.cfg") == Error.Ok && saved.GetValue("interface", "reduced_effects", false).AsBool() &&
                  saved.GetValue("d17_test", "preserve", "").AsString() == "sentinel",
                "reduced effects persisted without replacing other settings");
            Dust(f, at, Vector3.Back);
            f.FireShell(at, at + Vector3.Forward, 1f);
            f.Advance(0);
            Check(Count(tracks) == 0 && Count(dust) == 0 && Lights(f).Cast<object>().All(x => !Light(x).Visible) &&
                cam.HOffset == 0 && cam.VOffset == 0, "reduced effects suppress extras and shake");
            Check(Count(Layer(f, "Fire")) > 0, "essential firing cues preserved");
            fireBefore = Count(Layer(f, "Fire")); smokeBefore = Count(Layer(f, "Smoke"));
            Bomb(f, at, 1.1f);
            Check(Count(Layer(f, "Fire")) - fireBefore == 23 && Count(Layer(f, "Smoke")) - smokeBefore == 23,
                "reduced mode retains baseline bomb, suppresses extra plumes");
            await Capture("reduced-menu", size);
            GetTree().Paused = false;
        }
        else
        {
            var pause = sim.GetNode<PauseOverlay>("PauseOverlay");
            pause.Open();
            await Frames();
            Check(pause.FindChild("ReducedEffects", true, false) is null, "baseline has no reduced effects control");
            await Capture("reduced-menu", size);
            GetTree().Paused = false;
        }
        Check(world.CurrentTick == 0 && world.ComputeStateHash() == hash, "view-only effects preserve fixed simulation tick/hash");
        sim.QueueFree();
        await Frames();
        if (!_baseline)
        {
            // A fresh instance reads the preference, then restore default for the next resolution.
            var next = GD.Load<PackedScene>(SkirmishLaunch.MatchScene).Instantiate<SimDriver>();
            GetTree().Root.AddChild(next);
            next.SetProcess(false);
            Check(next.GetType().GetProperty("ReducedEffects")!.GetValue(next) is true, "fresh match reloads reduced effects");
            next.GetType().GetMethod("SetReducedEffects")!.Invoke(next, [false]);
            next.QueueFree();
            await Frames();
        }
    }

    private async Task SettingsProcess(bool write)
    {
        Check(System.Environment.GetEnvironmentVariable("BB_D17_ISOLATED_SETTINGS_TEST") == "1",
            "settings process has isolated app data");
        SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
        var sim = GD.Load<PackedScene>(SkirmishLaunch.MatchScene).Instantiate<SimDriver>();
        GetTree().Root.AddChild(sim);
        sim.SetProcess(false);
        if (write)
            sim.GetType().GetMethod("SetReducedEffects")!.Invoke(sim, [true]);
        Check(sim.GetType().GetProperty("ReducedEffects")!.GetValue(sim) is true,
            write ? "setting enabled from actual match" : "fresh process loads reduced effects");
        sim.QueueFree();
        await Frames();
    }

    private async void Run()
    {
        bool write = OS.GetCmdlineUserArgs().Contains("--bb-d17-write-settings");
        bool read = OS.GetCmdlineUserArgs().Contains("--bb-d17-read-settings");
        if (write || read)
        {
            try
            {
                await SettingsProcess(write);
                await SmokeSceneCleanup.Finish(this);
                GD.Print($"BB-D17 SETTINGS {(write ? "WRITE" : "READ")} OK");
                GetTree().Quit();
            }
            catch (Exception e) { GD.PushError($"BB-D17 SETTINGS FAILED: {e}"); GetTree().Quit(1); }
            return;
        }
        string settings = ProjectSettings.GlobalizePath("user://settings.cfg");
        byte[]? original = File.Exists(settings) ? File.ReadAllBytes(settings) : null;
        try
        {
            _baseline = OS.GetCmdlineUserArgs().Contains("--baseline");
            if (!_baseline)
            {
                using var cfg = new ConfigFile();
                cfg.Load("user://settings.cfg");
                cfg.SetValue("interface", "reduced_effects", false);
                cfg.SetValue("d17_test", "preserve", "sentinel");
                Check(cfg.Save("user://settings.cfg") == Error.Ok, "isolated test starts with effects enabled");
            }
            foreach (var size in new[] { new Vector2I(1280, 720), new Vector2I(1920, 1080) })
                await RunSize(size);
            await SmokeSceneCleanup.Finish(this);
            GD.Print($"BB-D17 {(_baseline ? "BASELINE" : "COMBAT EFFECTS")} SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D17 SMOKE FAILED: {e}");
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
