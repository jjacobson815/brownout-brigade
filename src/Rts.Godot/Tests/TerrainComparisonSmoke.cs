using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.World;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Repeatable scene captures; test-owned infantry reveal the first terrain rectangle of each kind.</summary>
public partial class TerrainComparisonSmoke : Node
{
    private static readonly BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    public override void _Ready() => CallDeferred(nameof(Run));

    private async Task Frames(int count)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Capture(string name)
    {
        string? dir = System.Environment.GetEnvironmentVariable("BB_D09_SCREENSHOTS");
        if (string.IsNullOrWhiteSpace(dir) || DisplayServer.GetName() == "headless") return;
        Directory.CreateDirectory(dir);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var image = GetViewport().GetTexture().GetImage();
        if (image.GetWidth() != 1280 || image.GetHeight() != 720 ||
            image.SavePng(Path.Combine(dir, name + ".png")) != Error.Ok)
            throw new InvalidOperationException("Invalid screenshot: " + name);
        GD.Print("PASS screenshot " + name);
    }

    private async void Run()
    {
        try
        {
            GetTree().CurrentScene = null;
            GetWindow().Size = new Vector2I(1280, 720);
            var data = SkirmishLaunch.DataDirectory();
            var rules = Rts.Core.Rules.RulesDatabase.LoadFromFile(Path.Combine(data, "rules.json"));
            foreach (var map in SkirmishLaunch.LoadMaps(data, rules))
            {
                SkirmishLaunch.Select(new SkirmishChoice(map.Id, "normal"));
                SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
                for (int i = 0; i < 120 && GetTree().CurrentScene is not SimDriver; i++) await Frames(1);
                var sim = GetTree().CurrentScene as SimDriver ?? throw new InvalidOperationException("No match");
                var cam = sim.GetNode<OrthoCamera>("Camera3D");
                cam.SetProcess(false);
                await Frames(20);
                await Capture(map.Id + "-edge");
                var world = (SimWorld)typeof(SimDriver).GetField("_world", Fields)!.GetValue(sim)!;
                foreach (var (kind, rectangles) in new[] { ("blocked", map.Blocked), ("opaque", map.Opaque) })
                {
                    if (rectangles.Count == 0) continue;
                    var rect = rectangles[0];
                    // Pick a passable adjacent tile, not a cell occupied by a rock.
                    var neighbors = Enumerable.Range(rect.X, rect.Width)
                        .SelectMany(x => new[] { new Int2(x, rect.Y - 1), new Int2(x, rect.Y + rect.Height) })
                        .Concat(Enumerable.Range(rect.Y, rect.Height)
                            .SelectMany(y => new[] { new Int2(rect.X - 1, y), new Int2(rect.X + rect.Width, y) }));
                    var tile = neighbors.First(world.Map.IsPassable);
                    world.SpawnUnitDirect(1, "infantry", tile);
                    cam.FocusOnWorldPosition(new Vector3(tile.X + .5f, 0f, tile.Y + .5f), setAsHome: false);
                    await Frames(30);
                    await Capture(map.Id + "-" + kind);
                }
            }
            GD.Print("BB-D09 TERRAIN SCREENSHOTS OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError("BB-D09 TERRAIN SCREENSHOTS FAILED: " + e);
            GetTree().Quit(1);
        }
    }
}
