using Godot;
using Rts.Core.Rules;
using Rts.Core.World;

namespace Rts.GodotApp;

/// <summary>Exercise real menu/Change map transitions with GC between every closing and opening.
/// Only this harness forces GC; the game never does.</summary>
public partial class MatchSceneLifecycleSmoke : Node
{
    private const int Cycles = 50;
    private readonly HashSet<ulong> _groundIds = new();

    public override void _Ready() => CallDeferred(nameof(Run));

    private async Task Frames(int count = 3)
    {
        for (int i = 0; i < count; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task<T> Scene<T>() where T : Node
    {
        for (int i = 0; i < 120; i++)
        {
            if (GetTree().CurrentScene is T scene)
            {
                await Frames();
                return scene;
            }
            await Frames(1);
        }
        throw new InvalidOperationException($"Scene {typeof(T).Name} did not open.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static Vector3 GroundUnder(Camera3D camera, Vector3 target)
    {
        Vector3 direction = -camera.GlobalBasis.Z;
        return target - direction * (target.Y / direction.Y);
    }

    private void VerifyMatch(SimDriver sim, MapDefinition map)
    {
        var snapshot = sim.CurrentSnapshot;
        Check(sim.MatchChoice.MapId == map.Id && snapshot.MapWidth == map.Width &&
              snapshot.MapHeight == map.Height, "fresh match and expected map dimensions");
        var ground = sim.GetNode<MeshInstance3D>("Ground");
        Check(ground.Mesh is PlaneMesh, "ground mesh missing");
        var plane = (PlaneMesh)ground.Mesh;
        Check(_groundIds.Add(plane.GetInstanceId()), "ground mesh reused across matches");
        Check(plane.Size == new Vector2(map.Width, map.Height) &&
              ground.Position == new Vector3(map.Width / 2f, 0, map.Height / 2f),
              "ground size and position");
        Check(plane.SubdivideWidth == 0 && plane.SubdivideDepth == 0 &&
              plane.CenterOffset == Vector3.Zero &&
              plane.GetAabb().Size == new Vector3(map.Width, 0, map.Height),
              "ground topology and orientation unchanged");
        Check(ground.GetSurfaceOverrideMaterial(0) is ShaderMaterial,
              "ground shader material override still present");
        var camera = sim.GetNode<Camera3D>("Camera3D");
        var buildings = snapshot.Buildings.Where(b => b.OwnerId == SimDriver.LocalPlayerId).ToArray();
        Check(buildings.Length > 0, "local buildings exist");
        // The ray through a model's center must hit an own building (a closer one
        // may occlude it). This uses the real triangle meshes and camera.
        Check(buildings.Any(b =>
        {
            var target = new Vector3(b.OriginTile.X + b.Footprint.X * .5f, .5f,
                b.OriginTile.Y + b.Footprint.Y * .5f);
            return sim.TryPickOwnBuildingAtWorldPoint(GroundUnder(camera, target), out int id) &&
                   buildings.Any(own => own.Id == id);
        }), "local triangle mesh picking available");
        var units = snapshot.Units.Where(u => u.OwnerId == SimDriver.LocalPlayerId).ToArray();
        if (units.Length > 0)
        {
            Check(units.Any(u =>
            {
                var target = new Vector3((float)u.Pos.X / snapshot.MilliPerTile,
                    (float)u.AltitudeMilli / snapshot.MilliPerTile + .3f,
                    (float)u.Pos.Y / snapshot.MilliPerTile);
                return sim.TryPickOwnUnitForSelection(GroundUnder(camera, target), out int id) &&
                       units.Any(own => own.Id == id);
            }), "local unit picking available");
        }
    }

    private async Task Cycle(int mapIndex, MapDefinition map)
    {
        var menu = await Scene<StartScreen>();
        var list = (ItemList)menu.FindChild("MapList", true, false)!;
        list.Select(mapIndex);
        list.EmitSignal(ItemList.SignalName.ItemSelected, (long)mapIndex);
        ((Button)menu.FindChild("StartMatch", true, false)!).EmitSignal(Button.SignalName.Pressed);
        var sim = await Scene<SimDriver>();
        sim.SetProcess(false);
        VerifyMatch(sim, map);
        var pause = sim.GetNode<PauseOverlay>("PauseOverlay");
        pause.Open();
        Check(pause.Visible && GetTree().Paused, "pause opened");
        ((Button)pause.FindChild("ChangeMap", true, false)!).EmitSignal(Button.SignalName.Pressed);
        await Scene<StartScreen>();
        Check(!GetTree().Paused && !IsInstanceValid(sim), "old match freed and menu unpaused");
    }

    private async Task Collect()
    {
        await Frames(3);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        await Frames(4);
    }

    private async void Run()
    {
        try
        {
            var tree = GetTree();
            tree.CurrentScene = null;
            ProcessMode = ProcessModeEnum.Always;
            string data = SkirmishLaunch.DataDirectory();
            var maps = SkirmishLaunch.LoadMaps(data, RulesDatabase.LoadFromFile(Path.Combine(data, "rules.json")));
            SkirmishLaunch.ChangeScene(tree, SkirmishLaunch.MenuScene);
            await Scene<StartScreen>();
            await Collect();
            for (int i = 0; i < Cycles; i++)
            {
                int index = i % maps.Length;
                await Cycle(index, maps[index]);
                await Collect();
                Check(tree.Root.GetChildren().All(n => n is not SimDriver), "no old match retained");
                GD.Print($"BB-D22 cycle={i + 1}/{Cycles} map={maps[index].Id} ground/picking/leave OK");
            }
            // The test explicitly shuts down the menu and cursor resources before the renderer.
            var current = tree.CurrentScene ?? throw new InvalidOperationException("Final menu missing");
            tree.CurrentScene = null;
            current.QueueFree();
            Input.SetCustomMouseCursor(null, Input.CursorShape.Move);
            Input.SetCustomMouseCursor(null, Input.CursorShape.Cross);
            Input.SetDefaultCursorShape(Input.CursorShape.Arrow);
            await Collect();
            Check(!IsInstanceValid(current), "final menu freed");
            GD.Print($"BB-D22 LIFECYCLE SMOKE OK cycles={Cycles} distinct-ground-meshes={_groundIds.Count}");
            tree.Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D22 LIFECYCLE SMOKE FAILED: {e}");
            GetTree().Quit(1);
        }
    }
}
