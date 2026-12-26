using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Actual scene/command adapter, disposable seeded world, no production hooks.</summary>
public partial class OrderVisualSmoke : Node
{
    private int _failures;
    private bool _baseline;
    private bool _d21Baseline;
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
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
    private static MeshInstance3D? Marker(Node3D? visual, string name) => visual?.GetNodeOrNull<MeshInstance3D>(name);
    private static bool Visible(Node3D? visual, string name) => Marker(visual, name)?.Visible == true;
    private static bool OrdersClear(Node3D? visual) =>
        !Visible(visual, "MoveOrder") && !Visible(visual, "AttackMoveOrder") && !Visible(visual, "AttackOrder");
    private static void Expire(Node3D? visual, SimSnapshot view) =>
        visual?.GetType().GetMethod("Advance")!.Invoke(visual, [1.0, view]);

    private async Task Capture(SimDriver sim, string tag, Vector2I size)
    {
        sim._Process(0);
        // The disposable fixture adds units/buildings after Ready. Settle fog presentation
        // using the local snapshot, not omniscient data, and without stepping the world.
        sim.GetNode<FogOverlay>("FogOverlay").Advance(sim.CurrentSnapshot.Visibility!, 1f);
        await Frames();
        string? dir = System.Environment.GetEnvironmentVariable("BB_D15_SCREENSHOTS");
        if (string.IsNullOrWhiteSpace(dir) || DisplayServer.GetName() == "headless") return;
        Directory.CreateDirectory(dir);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var image = GetViewport().GetTexture().GetImage();
        Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"actual {tag} {size}");
        Check(image.SavePng(Path.Combine(dir, $"{(_baseline || _d21Baseline ? "before" : "after")}-{tag}-{size.X}x{size.Y}.png")) == Error.Ok,
            $"saved {tag}");
    }

    private async void Run()
    {
        try
        {
            _baseline = OS.GetCmdlineUserArgs().Contains("--bb-d15-baseline");
            _d21Baseline = OS.GetCmdlineUserArgs().Contains("--bb-d21-baseline");
            foreach (var size in new[] { new Vector2I(1280, 720), new Vector2I(1920, 1080) })
            {
                if (DisplayServer.GetName() != "headless") GetWindow().Size = size;
                SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
                var sim = GD.Load<PackedScene>("res://Scenes/Main.tscn").Instantiate<SimDriver>();
                GetTree().Root.AddChild(sim);
                sim.SetProcess(false);
                sim.Audio.SetPaused(true); // Audio playback is covered by its own real-time smoke.
                var camera = sim.GetNode<OrthoCamera>("Camera3D");
                camera.SetProcess(false);
                var world = (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(sim)!;
                var field = typeof(SimDriver).GetField("_snapshot", Private)!;
                var visual = sim.GetNodeOrNull<Node3D>("OrderVisuals");
                Check(_baseline ? visual is null : visual is not null && OrdersClear(visual), "new match starts with no order mark");
                var barracks = world.SpawnBuildingDirect(1, "barracks", new Int2(12, 7));
                var factory = world.SpawnBuildingDirect(1, "war_factory", new Int2(16, 7));
                var defense = world.SpawnBuildingDirect(1, "pillbox", new Int2(19, 13));
                var enemy = world.SpawnUnitDirect(2, "light_tank", new Int2(19, 18));
                var hidden = world.SpawnUnitDirect(2, "light_tank", new Int2(56, 56));
                world.EnqueueCommand(new SetRallyPointCommand(1, barracks.Id, new Int2(14, 12)));
                world.EnqueueCommand(new SetRallyPointCommand(1, factory.Id, new Int2(20, 10)));
                world.Step();
                int fixtureTick = world.CurrentTick;
                var view = world.CreateSnapshotForPlayer(1);
                field.SetValue(sim, view);
                camera.FocusOnWorldPosition(new Vector3(15.5f, 0, 13.5f), setAsHome: false);
                await Frames();
                var own = view.Units.First(u => u.OwnerId == 1 && u.DefId == "light_tank");
                Check(view.Units.Any(u => u.Id == enemy.Id) && view.Units.All(u => u.Id != hidden.Id),
                    "visible target and hidden enemy filtered by actual world");
                sim.SetSelectedUnits([own.Id]);

                var moveTile = new Int2(14, 19);
                sim.SubmitCommand(new MoveUnitsCommand(1, [own.Id], moveTile));
                Check(_baseline ? OrdersClear(visual) : Visible(visual, "MoveOrder") &&
                    !Visible(visual, "AttackOrder") && !Visible(visual, "AttackMoveOrder"), "move has its own one-shot mark");
                await Capture(sim, "move", size);
                if (!_baseline) Check(Marker(visual, "MoveOrder")!.Position.IsEqualApprox(new Vector3(14.5f, .09f, 19.5f)), "move mark at ordered tile");

                sim.SubmitCommand(new AttackMoveCommand(1, [own.Id], new Int2(17, 19)));
                Check(_baseline ? OrdersClear(visual) : Visible(visual, "AttackMoveOrder") &&
                    !Visible(visual, "MoveOrder"), "attack-move replaces move mark");
                await Capture(sim, "attack-move", size);

                sim.SubmitCommand(new AttackTargetCommand(1, [own.Id], enemy.Id));
                Check(_baseline ? OrdersClear(visual) : Visible(visual, "AttackOrder") &&
                    !Visible(visual, "AttackMoveOrder"), "visible enemy gets a separate attack target mark");
                await Capture(sim, "attack", size);
                if (!_baseline)
                {
                    var counts = new[] { "MoveOrder", "AttackMoveOrder", "AttackOrder" }.Select(n => Marker(visual, n)!.Mesh!.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length).ToArray();
                    Check(counts.Distinct().Count() == 3, "all three marks have different geometry, not color alone");
                    Vector3[] Vertices(string name) => Marker(visual, name)!.Mesh!.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var moveVertices = Vertices("MoveOrder");
                    bool AxisSymmetric(Vector3 v) => moveVertices.Any(w => w.IsEqualApprox(new Vector3(-v.X, v.Y, v.Z))) &&
                        moveVertices.Any(w => w.IsEqualApprox(new Vector3(v.X, v.Y, -v.Z)));
                    if (_d21Baseline)
                    {
                        Check(moveVertices.Length == 18 && !moveVertices.All(AxisSymmetric), "D21 baseline direction arrow is asymmetric");
                    }
                    else
                    {
                        Check(moveVertices.Length == 24 && moveVertices.All(AxisSymmetric), "D21 four symmetric strokes aim at center, not a direction");
                        Check(moveVertices.All(v => new Vector2(v.X, v.Z).Length() >= .25f), "D21 center stays open at commanded spot");
                    }
                    foreach (string name in new[] { "AttackMoveOrder", "AttackOrder" })
                    {
                        var vertices = Vertices(name);
                        var bytes = vertices.SelectMany(v => BitConverter.GetBytes(v.X).Concat(BitConverter.GetBytes(v.Y)).Concat(BitConverter.GetBytes(v.Z))).ToArray();
                        GD.Print($"BB-D21 unchanged geometry {name} vertices={vertices.Length} sha={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))}");
                    }
                    Expire(visual, view);
                    Check(OrdersClear(visual), "order mark expires");
                    sim.SubmitCommand(new MoveUnitsCommand(1, [own.Id], moveTile));
                    sim.SubmitCommand(new StopCommand(1, [own.Id]));
                    Check(OrdersClear(visual), "Stop clears the previous order mark");
                    sim.SubmitCommand(new AttackTargetCommand(1, [own.Id], hidden.Id));
                    Check(OrdersClear(visual), "hidden enemy ID never gets marker");
                    sim.SubmitCommand(new MoveUnitsCommand(1, [own.Id], new Int2(60, 0)));
                    Check(OrdersClear(visual), "new unseen ground tile never gets marker");
                    sim.SubmitCommand(new MoveUnitsCommand(2, [enemy.Id], moveTile));
                    Check(OrdersClear(visual), "opponent submission never gets marker");
                }
                else Expire(visual, view);

                sim.SetSelectedUnits([]);
                sim.SelectBuilding(barracks.Id);
                await Capture(sim, "barracks-rally", size);
                var flag = sim.GetNode<Node3D>("RallyMarker");
                Check(flag.Visible && (_baseline ? !Visible(visual, "RallyLine") : Visible(visual, "RallyLine")),
                    "existing flag preserved, selected Barracks has connecting line");
                if (!_baseline)
                {
                    sim.SelectBuilding(factory.Id);
                    sim._Process(0);
                    var b = view.Buildings.Single(x => x.Id == factory.Id);
                    var rally = b.RallyPoint!.Value;
                    var origin = new Vector3(b.OriginTile.X + b.Footprint.X * .5f, 0, b.OriginTile.Y + b.Footprint.Y * .5f);
                    var dest = new Vector3(rally.X + .5f, 0, rally.Y + .5f);
                    Check(Visible(visual, "RallyLine") && Mathf.IsEqualApprox(Marker(visual, "RallyLine")!.Scale.Z, origin.DistanceTo(dest)),
                        "War Factory line follows its own rally point");
                }
                sim.SetSelectedUnits([]);
                sim.BeginPlacementMode("gun_turret");
                sim.UpdateHoveredTile(new Vector3(20.5f, 0, 11.5f));
                await Capture(sim, "placement-range", size);
                Check(_baseline ? !Visible(visual, "DefenseRange") : Visible(visual, "DefenseRange"), "defense placement shows range");
                if (!_baseline)
                {
                    var def = sim.Rules.GetBuilding("gun_turret");
                    float radius = def.AttackRangeMilli / (float)view.MilliPerTile;
                    Aabb aabb = Marker(visual, "DefenseRange")!.Mesh!.GetAabb();
                    Check(Mathf.Abs(aabb.Size.X - (def.Footprint.X + radius * 2)) < .11f &&
                        Mathf.Abs(aabb.Size.Z - (def.Footprint.Y + radius * 2)) < .11f,
                        "range outline follows actual footprint-edge distance and rule radius");
                }
                sim.CancelPlacementMode();
                sim.SelectBuilding(defense.Id);
                await Capture(sim, "selected-range", size);
                Check(_baseline ? !Visible(visual, "DefenseRange") : Visible(visual, "DefenseRange"), "selected own defense shows range");
                if (!_baseline)
                {
                    var def = sim.Rules.GetBuilding("pillbox");
                    float radius = def.AttackRangeMilli / (float)view.MilliPerTile;
                    Check(Mathf.Abs(Marker(visual, "DefenseRange")!.Mesh!.GetAabb().Size.X - (def.Footprint.X + radius * 2)) < .11f,
                        "changing defense recalculates exact rule range");
                    sim.SelectBuilding(barracks.Id);
                    sim._Process(0);
                    Check(!Visible(visual, "DefenseRange") && Visible(visual, "RallyLine"), "deselecting defense hides range");
                    sim.SetSelectedUnits([own.Id]);
                    sim.SubmitCommand(new MoveUnitsCommand(1, [own.Id], moveTile));
                    field.SetValue(sim, view with { Match = view.Match with { Phase = MatchPhase.Ended } });
                    sim._Process(0);
                    Check(OrdersClear(visual) && !Visible(visual, "DefenseRange") && !Visible(visual, "RallyLine") && !flag.Visible,
                        "match end clears all new marks and rally flag");
                }
                Check(world.CurrentTick == fixtureTick, "visual smoke did not advance the prepared simulation");
                sim.QueueFree();
                await Frames();
            }
            // Dispose and re-enter a fresh real scene; no previous marker can carry over.
            SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
            var restart = GD.Load<PackedScene>("res://Scenes/Main.tscn").Instantiate<SimDriver>();
            GetTree().Root.AddChild(restart);
            restart.SetProcess(false);
            var fresh = restart.GetNodeOrNull<Node3D>("OrderVisuals");
            Check(OrdersClear(fresh) && !Visible(fresh, "DefenseRange") && !Visible(fresh, "RallyLine") &&
                !restart.GetNode<Node3D>("RallyMarker").Visible, "fresh match has no leftover order/range/rally visuals");
            restart.QueueFree();
            await Frames();
            await SmokeSceneCleanup.Finish(this);
            if (_failures != 0) throw new InvalidOperationException($"{_failures} order visual checks failed");
            GD.Print($"BB-D15 {(_baseline ? "BASELINE" : "MARKER")} SMOKE OK");
            GetTree().Quit(0);
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D15 SMOKE FAILED: {e}");
            GetTree().Quit(1);
        }
    }
}
