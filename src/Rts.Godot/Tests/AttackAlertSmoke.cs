using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Rts.Core.Vision;
using System.Collections;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Disposable local-view fixture; the same capture harness builds on the exact previous revision.</summary>
public partial class AttackAlertSmoke : Node
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private int _failures;
    private bool _baseline;
    private void Check(bool condition, string label)
    {
        if (condition) GD.Print($"PASS {label}");
        else { _failures++; GD.Print($"FAIL {label}"); }
    }

    public override void _Ready() => CallDeferred(nameof(Run));
    private async Task Frames(int count = 2)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
    private static void KeyPress(OrthoCamera camera, Key key) =>
        camera._UnhandledInput(new InputEventKey { Keycode = key, Pressed = true });
    private static int ActiveCount(dynamic tracker, int tick) =>
        ((IEnumerable)tracker.Active(tick)).Cast<object>().Count();
    private static Vector3 World(MilliPos position, int milli) => new(position.X / (float)milli, 0, position.Y / (float)milli);

    private async Task Capture(SimDriver sim, string tag, Vector2I size)
    {
        string? dir = System.Environment.GetEnvironmentVariable("BB_D14_SCREENSHOTS");
        sim._Process(0);
        // The disposable fixture spawns additional own units after _Ready. Settle ONLY the presentation fog fade
        // from the same player-filtered snapshot so the camera proof does not show an artificially black tile.
        sim.GetNode<FogOverlay>("FogOverlay").Advance(sim.CurrentSnapshot.Visibility!, 1f);
        await Frames();
        if (string.IsNullOrWhiteSpace(dir) || DisplayServer.GetName() == "headless") return;
        Directory.CreateDirectory(dir);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var image = GetViewport().GetTexture().GetImage();
        Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"actual {tag} {size}");
        Check(image.SavePng(Path.Combine(dir, $"{(_baseline ? "before" : "after")}-{tag}-{size.X}x{size.Y}.png")) == Error.Ok,
            $"saved {tag}");
    }

    private async void Run()
    {
        try
        {
            _baseline = OS.GetCmdlineUserArgs().Contains("--bb-d14-baseline");
            foreach (var size in new[] { new Vector2I(1280, 720), new Vector2I(1920, 1080) })
            {
                if (DisplayServer.GetName() != "headless") GetWindow().Size = size;
                SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
                var sim = GD.Load<PackedScene>("res://Scenes/Main.tscn").Instantiate<SimDriver>();
                GetTree().Root.AddChild(sim);
                sim.SetProcess(false);
                var camera = sim.GetNode<OrthoCamera>("Camera3D");
                camera.SetProcess(false);
                var world = (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(sim)!;
                var snapshotField = typeof(SimDriver).GetField("_snapshot", Private)!;
                var property = typeof(SimDriver).GetProperty("AttackAlerts");
                dynamic tracker = property?.GetValue(sim)!;
                Check(_baseline ? tracker is null : tracker is not null, "attack alert tracker available only after fix");
                var refinery = world.SpawnBuildingDirect(1, "refinery", new Int2(10, 19), spawnAttachedUnit: false);
                var miner = world.SpawnUnitDirect(1, "harvester", new Int2(14, 20));
                var far = world.SpawnUnitDirect(1, "harvester", new Int2(40, 8));
                var view = world.CreateSnapshotForPlayer(1);
                int milli = view.MilliPerTile;
                var refineryPos = new MilliPos((2 * refinery.OriginTile.X + 3) * milli / 2, (2 * refinery.OriginTile.Y + 2) * milli / 2);
                var hiddenHit = new AttackEventSnapshot(0, 0, default, refineryPos, 20, 1, "hidden-weapon", 0, IsFromHidden: true);
                SimSnapshot first = view with { CurrentTick = 1, Buildings = view.Buildings.Select(b => b.Id == refinery.Id
                    ? b with { Hp = b.Hp - 20 } : b).ToArray(), RecentAttacks = [hiddenHit] };
                snapshotField.SetValue(sim, first);
                if (tracker is not null) tracker.Observe(view, first);
                camera.FocusOnWorldPosition(new Vector3(14, 0, 16), setAsHome: false);
                await Capture(sim, "building-hit", size);
                var label = sim.FindChild("AttackAlertLabel", true, false) as Label;
                Check(_baseline ? label is null : label?.Text == "Ore Refinery under attack",
                    "actual sidebar shows only our known victim, no attacker metadata");

                var near = first with { CurrentTick = 2, Units = first.Units.Select(u => u.Id == miner.Id
                    ? u with { Hp = u.Hp - 10 } : u).ToArray() };
                var distant = near with { CurrentTick = 3, Units = near.Units.Select(u => u.Id == far.Id
                    ? u with { Hp = u.Hp - 10 } : u).ToArray() };
                if (tracker is not null)
                {
                    Check(ActiveCount(tracker, 1) == 1 && (string?)tracker.CurrentText(1) == "Ore Refinery under attack", "first hit emits one localized alert");
                    tracker.Observe(first, near);
                    Check(ActiveCount(tracker, 2) == 1 && (int)tracker.Last.Tick == 1, "nearby miner hit coalesced within ten seconds");
                    tracker.Observe(near, distant);
                    Check(ActiveCount(tracker, 3) == 2 && (string?)tracker.CurrentText(3) == "Ore Miner under attack", "separate area can alert immediately");
                    var visibleAlerts = typeof(Minimap).GetMethod("VisibleAttackAlerts", BindingFlags.Static | BindingFlags.NonPublic)!;
                    var fogged = distant with { Visibility = new VisibilitySnapshot(distant.MapWidth, distant.MapHeight,
                        Enumerable.Repeat(VisibilityState.Unexplored, distant.MapWidth * distant.MapHeight).ToArray()) };
                    int Markers(SimSnapshot v) => ((IEnumerable)visibleAlerts.Invoke(null, [v, (object)tracker])!).Cast<object>().Count();
                    Check(Markers(distant) == 2 && Markers(fogged) == 0 && Markers(distant with { ViewerPlayerId = null }) == 0,
                        "minimap flashes only current visible local-view spots");
                }
                snapshotField.SetValue(sim, distant);
                camera.FocusOnWorldPosition(new Vector3(14, 0, 16), setAsHome: false);
                Vector3 before = camera.GlobalPosition;
                KeyPress(camera, Key.L);
                Vector3 actual = camera.GlobalPosition;
                if (!_baseline)
                {
                    camera.FocusOnWorldPosition(World(distant.Units.Single(u => u.Id == far.Id).Pos, milli), setAsHome: false);
                    Check(actual.IsEqualApprox(camera.GlobalPosition) && actual.DistanceTo(before) > 1f, "L centers exact last own victim");
                    Vector2 projected = camera.UnprojectPosition(World(distant.Units.Single(u => u.Id == far.Id).Pos, milli));
                    Check(projected.DistanceTo(GetViewport().GetVisibleRect().Size * 0.5f) < 2f,
                        "last victim projects to the actual viewport center");
                    Check(ActiveCount(tracker!, 3) == 2, "camera jump does not consume alerts");
                }
                else Check(actual.IsEqualApprox(before), "baseline has no last-alert shortcut");
                await Capture(sim, "miner-hit-camera", size);
                if (!_baseline)
                {
                    Check(label?.Text == "Ore Miner under attack", "actual miner alert line");
                    Vector3 alertCamera = camera.GlobalPosition;
                    GetTree().Paused = true;
                    KeyPress(camera, Key.Home);
                    KeyPress(camera, Key.L);
                    tracker!.Observe(near, distant);
                    Check(camera.GlobalPosition.IsEqualApprox(alertCamera) && ActiveCount(tracker, 3) == 2,
                        "pause holds camera and repeated tick cannot advance or duplicate alerts");
                    GetTree().Paused = false;
                    KeyPress(camera, Key.Home);
                    actual = camera.GlobalPosition;
                    var yard = view.Buildings.Single(b => b.OwnerId == 1 && b.DefId == "conyard");
                    camera.FocusOnWorldPosition(new Vector3(yard.OriginTile.X + yard.Footprint.X / 2f, 0,
                        yard.OriginTile.Y + yard.Footprint.Y / 2f), setAsHome: false);
                    Check(actual.IsEqualApprox(camera.GlobalPosition), "Home centers living own Construction Yard");
                    Check(ActiveCount(tracker, 82) == 1 && ActiveCount(tracker, 83) == 0 &&
                        (string?)tracker.CurrentText(83) is null, "display expires at four simulation seconds");
                    var early = distant with { CurrentTick = 200,
                        Buildings = distant.Buildings.Select(b => b.Id == refinery.Id ? b with { Hp = b.Hp - 1 } : b).ToArray() };
                    tracker.Observe(distant, early);
                    Check((int)tracker.Last.Tick == 3, "199 ticks after first hit still suppressed");
                    var allowed = early with { CurrentTick = 201,
                        Buildings = early.Buildings.Select(b => b.Id == refinery.Id ? b with { Hp = b.Hp - 1 } : b).ToArray() };
                    tracker.Observe(early, allowed);
                    Check((int)tracker.Last.Tick == 201 && (string?)tracker.CurrentText(201) == "Ore Refinery under attack", "200 ticks allow same area again");
                    var invalid = allowed with { ViewerPlayerId = null, CurrentTick = 402,
                        Buildings = allowed.Buildings.Select(b => b.Id == refinery.Id ? b with { Hp = b.Hp - 1 } : b).ToArray() };
                    tracker.Observe(allowed, invalid);
                    Check((int)tracker.Last.Tick == 201, "unfiltered snapshot rejected");
                    var enemyCopy = allowed.Units.First(u => u.Id == miner.Id) with { Id = 9876, OwnerId = 2 };
                    var enemyOld = allowed with { CurrentTick = 402, Units = allowed.Units.Append(enemyCopy).ToArray() };
                    var enemyHit = enemyOld with { CurrentTick = 403, Units = enemyOld.Units.Select(u => u.Id == enemyCopy.Id ? u with { Hp = u.Hp - 50 } : u).ToArray() };
                    tracker.Observe(enemyOld, enemyHit);
                    Check((int)tracker.Last.Tick == 201, "enemy damage cannot produce an alert");
                    var lost = enemyHit.Units.Single(u => u.Id == miner.Id);
                    var lethal = enemyHit with { CurrentTick = 404, Units = enemyHit.Units.Where(u => u.Id != miner.Id).ToArray(),
                        RecentDestructions = [new DestructionEventSnapshot(lost.Id, 1, lost.DefId, false, lost.Pos, lost.Pos.ToTile(milli), 0, default, default)] };
                    tracker.Observe(enemyHit, lethal);
                    Check((int)tracker.Last.Tick == 404 && (string?)tracker.CurrentText(404) == "Ore Miner under attack", "known lethal own miner hit alerts without naming attacker");
                    var sold = lethal with { CurrentTick = 605, Buildings = lethal.Buildings.Where(b => b.Id != refinery.Id).ToArray(), RecentDestructions = [] };
                    tracker.Observe(lethal, sold);
                    Check((int)tracker.Last.Tick == 404, "building removed without destruction event does not alert");
                    // Real simulation integration: restore the actual world snapshot and a fresh local tracker.
                    var enemy = world.SpawnUnitDirect(2, "heavy_tank", new Int2(13, 24));
                    world.EnqueueCommand(new AttackTargetCommand(2, [enemy.Id], refinery.Id));
                    snapshotField.SetValue(sim, world.CreateSnapshotForPlayer(1));
                    dynamic realTracker = Activator.CreateInstance(property!.PropertyType, sim.Rules, 1)!;
                    property.SetValue(sim, realTracker);
                    // This smoke tests visual alerts, not audio playback; audio has its own smoke gate.
                    sim.Audio.SetPaused(true);
                    for (int i = 0; i < 180 && realTracker.Last is null; i++)
                        sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
                    Check(realTracker.Last is not null && ((string)realTracker.Last.Text).EndsWith("under attack"),
                        "real SimDriver tick observes actual simulation damage");
                }
                sim.QueueFree();
                await Frames();
            }
            if (_failures != 0) throw new InvalidOperationException($"{_failures} attack alert checks failed");
            GD.Print($"BB-D14 {(_baseline ? "BASELINE" : "ALERT")} SMOKE OK");
            GetTree().Quit(0);
        }
        catch (Exception e)
        {
            GetTree().Paused = false;
            GD.PushError($"BB-D14 SMOKE FAILED: {e}");
            GetTree().Quit(1);
        }
    }
}
