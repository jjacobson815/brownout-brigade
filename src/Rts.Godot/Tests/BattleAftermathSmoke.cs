using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Vision;
using System.Collections;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Same seed/tick and visual ages on both revisions; exercises real discarded unit models and particle pools.</summary>
public partial class BattleAftermathSmoke : Node
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private bool _baseline;
    private int _failures;
    private void Check(bool condition, string label)
    {
        if (condition) GD.Print($"PASS {label}");
        else { _failures++; GD.Print($"FAIL {label}"); }
    }
    public override void _Ready() => CallDeferred(nameof(Run));
    private async Task Frames(int n = 2)
    {
        for (int i = 0; i < n; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
    private static IList Pool(BattleEffects effects, string name) =>
        (IList)typeof(BattleEffects).GetField(name, Private)!.GetValue(effects)!;
    private static Node3D Root(object value) => (Node3D)value.GetType().GetProperty("Root")!.GetValue(value)!;
    private static ParticleLayer Layer(BattleEffects effects, string name) => effects.GetNode<ParticleLayer>(name);
    private static int Count(ParticleLayer layer) => (int)typeof(ParticleLayer).GetField("_count", Private)!.GetValue(layer)!;
    private static void SetView(BattleEffects effects, SimSnapshot view) =>
        typeof(BattleEffects).GetMethod("SetViewerSnapshot")?.Invoke(effects, [view]);
    private static void Sync(SimDriver sim, BattleEffects effects, int steps, float delta)
    {
        var method = typeof(SimDriver).GetMethod("SyncVisuals", Private)!;
        for (int i = 0; i < steps; i++)
        {
            method.Invoke(sim, [1f, delta]);
            effects.Advance(delta);
        }
    }
    private async Task Capture(SimDriver sim, string tag, Vector2I size)
    {
        sim.GetNode<FogOverlay>("FogOverlay").Advance(sim.CurrentSnapshot.Visibility!, 1f);
        await Frames();
        string? dir = System.Environment.GetEnvironmentVariable("BB_D16_SCREENSHOTS");
        if (string.IsNullOrWhiteSpace(dir) || DisplayServer.GetName() == "headless") return;
        Directory.CreateDirectory(dir);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var image = GetViewport().GetTexture().GetImage();
        Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"actual {tag} {size}");
        Check(image.SavePng(Path.Combine(dir, $"{(_baseline ? "before" : "after")}-{tag}-{size.X}x{size.Y}.png")) == Error.Ok,
            $"saved {tag}");
    }
    private Node3D Dummy(SimDriver sim, Vector3 position)
    {
        var model = new Node3D { Position = position };
        sim.AddChild(model);
        return model;
    }
    private void CheckParticleFifo(ParticleLayer layer, int limit)
    {
        for (int i = 0; i <= limit; i++)
            layer.Emit(new Particle { Position = new Vector3(i, 0, 0), Life = 10, StartSize = 1, EndSize = 1,
                StartColor = Colors.White, EndColor = Colors.White });
        Particle[] particles = (Particle[])typeof(ParticleLayer).GetField("_particles", Private)!.GetValue(layer)!;
        Check(Count(layer) == limit && particles[0].Position.X == 1 && particles[limit - 1].Position.X == limit,
            $"{layer.Name} hard cap {limit}, oldest first");
    }

    private async void Run()
    {
        try
        {
            _baseline = OS.GetCmdlineUserArgs().Contains("--bb-d16-baseline");
            foreach (var size in new[] { new Vector2I(1280, 720), new Vector2I(1920, 1080) })
            {
                if (DisplayServer.GetName() != "headless") GetWindow().Size = size;
                SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
                var sim = GD.Load<PackedScene>("res://Scenes/Main.tscn").Instantiate<SimDriver>();
                GetTree().Root.AddChild(sim);
                sim.SetProcess(false);
                sim.Audio.SetPaused(true);
                var camera = sim.GetNode<OrthoCamera>("Camera3D");
                camera.SetProcess(false);
                camera.FocusOnWorldPosition(new Vector3(14.5f, 0, 17.5f), setAsHome: false);
                var effects = sim.GetNode<BattleEffects>("BattleEffects");
                var world = (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(sim)!;
                var field = typeof(SimDriver).GetField("_snapshot", Private)!;
                var building = world.SpawnBuildingDirect(1, "refinery", new Int2(10, 19), spawnAttachedUnit: false);
                var view = world.CreateSnapshotForPlayer(1);
                var damaged = view.Buildings.Single(b => b.Id == building.Id);
                var smoke = Layer(effects, "Smoke");
                var scorch = Layer(effects, "Scorch");
                field.SetValue(sim, view);
                SetView(effects, view);
                Sync(sim, effects, 1, 0f);
                var buildingViews = (IDictionary)typeof(SimDriver).GetField("_buildingVisuals", Private)!.GetValue(sim)!;
                var animate = typeof(SimDriver).GetMethod("AnimateBuilding", Private)!;
                int prior = Count(smoke);
                animate.Invoke(sim, [damaged, buildingViews[building.Id]!, .5f, .1f]);
                Check(Count(smoke) == prior, "existing exact 50 percent threshold does not emit building smoke");
                animate.Invoke(sim, [damaged, buildingViews[building.Id]!, .49f, .1f]);
                Check(Count(smoke) == prior + 1, "existing below-half building emits smoke");

                var tank = view.Units.Single(u => u.OwnerId == 1 && u.DefId == "heavy_tank");
                var loss = new DestructionEventSnapshot(tank.Id, 1, tank.DefId, false, tank.Pos, tank.Pos.ToTile(view.MilliPerTile),
                    tank.AltitudeMilli, tank.Heading, tank.AimHeading ?? tank.Heading);
                // Feed actual filtered visuals an observed loss and our own damaged building, without stepping Core.
                var aftermath = view with
                {
                    Units = view.Units.Where(u => u.Id != tank.Id).ToArray(),
                    Buildings = view.Buildings.Select(b => b.Id == building.Id ? b with { Hp = b.MaxHp * 2 / 5 } : b).ToArray(),
                    RecentDestructions = [loss]
                };
                field.SetValue(sim, aftermath);
                SetView(effects, aftermath);
                typeof(SimDriver).GetMethod("PlayTickEvents", Private)!.Invoke(sim, null);
                var wrecks = Pool(effects, "_wrecks");
                Check(wrecks.Count == 1, "actual destruction transferred vehicle model to wreck pool");
                var wreck = Root(wrecks[0]!);
                Sync(sim, effects, 20, .05f);
                Check(wreck.Visible && Count(scorch) > 0 && Count(smoke) > 0, "visible wreck, scorch and smoke present");
                await Capture(sim, "visible-aftermath", size);

                // Loss of current vision must hide lingering effects. Keep explored terrain for a stronger negative case.
                var fogged = aftermath with { Visibility = new VisibilitySnapshot(view.MapWidth, view.MapHeight,
                    Enumerable.Repeat(VisibilityState.Explored, view.MapWidth * view.MapHeight).ToArray()) };
                field.SetValue(sim, fogged);
                SetView(effects, fogged);
                Sync(sim, effects, 1, 0f);
                if (_baseline)
                    Check(wreck.Visible, "baseline wreck root remains visible in explored fog");
                else
                {
                    Check(!wreck.Visible, "wreck hidden immediately in explored fog");
                    foreach (string name in new[] { "Scorch", "Pocks", "Smoke", "Fire", "Chunks" })
                        Check(Layer(effects, name).Multimesh.VisibleInstanceCount == 0, $"{name} draws nothing in explored fog");
                    int hiddenSmoke = Count(smoke);
                    effects.DamageSmoke(new Vector3(12, 0, 20), 1f, false);
                    Check(Count(smoke) == hiddenSmoke, "hidden damaged source cannot emit new smoke");
                    SetView(effects, fogged with { ViewerPlayerId = null });
                    effects.Advance(0);
                    Check(!wreck.Visible && smoke.Multimesh.VisibleInstanceCount == 0, "unfiltered snapshot fails closed");
                }
                await Capture(sim, "fogged-aftermath", size);

                field.SetValue(sim, aftermath);
                SetView(effects, aftermath);
                Sync(sim, effects, 220, .05f); // same observed tick, age about 12 seconds on both revisions
                Check(wrecks.Count == 1 && wreck.Visible, "wreck stays for its existing life");
                if (!_baseline)
                {
                    var fade = wrecks[0]!.GetType().GetProperty("FadeMaterial")!.GetValue(wrecks[0]) as StandardMaterial3D;
                    Check(fade is not null && fade.AlbedoColor.A > 0 && fade.AlbedoColor.A < 1, "late wreck genuinely fades");
                }
                await Capture(sim, "late-aftermath", size);
                Sync(sim, effects, 60, .05f);
                Check(wrecks.Count == 0, "wreck expires on schedule");
                Check(world.CurrentTick == 0, "aftereffects did not mutate or advance world");

                if (!_baseline)
                {
                    // Stress only after all captures: ensure actual bounded containers evict oldest, not newest.
                    var first = Dummy(sim, new Vector3(14, 0, 17));
                    effects.LeaveVehicleWreck(first, 1);
                    for (int i = 0; i < 48; i++) effects.LeaveVehicleWreck(Dummy(sim, new Vector3(14, 0, 17)), 1);
                    Check(Pool(effects, "_wrecks").Count == 48 && first.IsQueuedForDeletion() && !first.Visible,
                        "vehicle wreck cap48 and oldest eviction");
                    first = Dummy(sim, new Vector3(14, 0, 17));
                    effects.CollapseBuilding(first, 1);
                    for (int i = 0; i < 24; i++) effects.CollapseBuilding(Dummy(sim, new Vector3(14, 0, 17)), 1);
                    Check(Pool(effects, "_buildingRemains").Count == 24 && first.IsQueuedForDeletion() && !first.Visible,
                        "building remains cap24 and oldest eviction");
                    first = Dummy(sim, new Vector3(14, 0, 17));
                    effects.LeaveBody(first);
                    for (int i = 0; i < 48; i++) effects.LeaveBody(Dummy(sim, new Vector3(14, 0, 17)));
                    Check(Pool(effects, "_bodies").Count == 48 && first.IsQueuedForDeletion() && !first.Visible,
                        "body remains cap48 and oldest eviction");
                }
                foreach (var (name, limit) in new[] { ("Scorch", 240), ("Pocks", 400), ("Smoke", 1400), ("Fire", 1400), ("Chunks", 500) })
                    CheckParticleFifo(Layer(effects, name), limit);
                // Retain a reference deliberately: a scene-owned fog texture must be released at scene teardown,
                // rather than waiting for a non-deterministic managed finalizer at renderer shutdown.
                var textureField = typeof(FogOverlay).GetField("_texture", Private)!;
                var texture = (ImageTexture)textureField.GetValue(sim.GetNode<FogOverlay>("FogOverlay"))!;
                sim.QueueFree();
                await Frames();
                if (!_baseline)
                    Check(!GodotObject.IsInstanceValid(texture), "scene teardown explicitly releases owned fog texture");
                else texture.Dispose(); // diagnostic fixture cleanup only on the pre-fix comparison
            }
            if (_failures != 0) throw new InvalidOperationException($"{_failures} aftermath checks failed");
            GD.Print($"BB-D16 {(_baseline ? "BASELINE" : "AFTERMATH")} SMOKE OK");
            GetTree().Quit(0);
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D16 SMOKE FAILED: {e}");
            GetTree().Quit(1);
        }
    }
}
