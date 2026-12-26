using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Actual fixed control positions and key badges throughout a local tech progression.</summary>
public partial class CardStabilitySmoke : Node
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly ProductionTab[] Tabs =
        [ProductionTab.Buildings, ProductionTab.Defenses, ProductionTab.Infantry, ProductionTab.Vehicles, ProductionTab.Aircraft];
    private static readonly Key[] TabKeys = [Key.F1, Key.F2, Key.F3, Key.F4, Key.F5];
    private static readonly string[] Keys = ["Z", "X", "C", "V", "B", "N", "M", ","];
    private static readonly string[][] Expected =
    [
        ["Power Plant", "Ore Refinery", "Barracks", "War Factory", "Airfield"],
        ["Pillbox", "Gun Turret", "Flak Turret"],
        ["Rifle Infantry", "Rocket Infantry"],
        ["Ore Miner", "Lancer Tank", "Mauler Tank"],
        ["Vulture Bomber"]
    ];
    private readonly List<string> _failures = [];
    private void Check(bool condition, string label)
    {
        if (!condition) _failures.Add(label);
        GD.Print((condition ? "PASS " : "FAIL ") + label);
    }
    public override void _Ready() => CallDeferred(nameof(Run));
    private async Task Frames(int n = 3)
    {
        for (int i = 0; i < n; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
    private async Task Capture(string tag, Vector2I size)
    {
        string? folder = System.Environment.GetEnvironmentVariable("BB_D31_SCREENSHOTS");
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var image = GetViewport().GetTexture().GetImage();
        Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"actual {tag} {size}");
        Check(image.SavePng(Path.Combine(folder, $"{tag}-{size.X}x{size.Y}.png")) == Error.Ok, $"screenshot saved {tag}");
    }

    private async Task RunSize(Vector2I size)
    {
        if (DisplayServer.GetName() == "headless")
            GetWindow().ContentScaleAspect = Window.ContentScaleAspectEnum.Keep;
        else GetWindow().Size = size;
        await Frames();
        Check(GetViewport().GetVisibleRect().Size.IsEqualApprox(new Vector2(1280,720)),
            $"logical 1280x720 canvas for {size}: {GetViewport().GetVisibleRect().Size}");
        TextSizePreferences.Save(UiTextSize.Normal);
        SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
        var sim = GD.Load<PackedScene>(SkirmishLaunch.MatchScene).Instantiate<SimDriver>();
        GetTree().Root.AddChild(sim);
        sim.SetProcess(false);
        sim.Audio.SetPaused(true);
        await Frames(4);
        var world = new SimWorld(sim.Rules, seed: 2026, mapWidth: 64, mapHeight: 64, playerIds: [1,2]);
        typeof(SimDriver).GetField("_world", Private)!.SetValue(sim, world);
        var snapshotField = typeof(SimDriver).GetField("_snapshot", Private)!;
        world.SpawnBuildingDirect(1, "conyard", new Int2(8,8));
        world.SpawnBuildingDirect(2, "conyard", new Int2(50,50));
        var camera = sim.GetNode<OrthoCamera>("Camera3D");
        camera.SetProcess(false);
        camera.Size = 28;
        camera.FocusOnWorldPosition(new Vector3(15,0,15), setAsHome: false);
        sim.GetNode<BoxSelector>("BoxSelector").SetProcess(false);
        var sidebar = sim.GetNode<SidebarUI>("Sidebar/SidebarPanel");
        var grid = (GridContainer)typeof(SidebarUI).GetField("_grid", Private)!.GetValue(sidebar)!;
        var scroll = (ScrollContainer)sidebar.FindChild("ProductionCardScroll", true, false)!;
        var baseline = new Dictionary<string, (string Key, Rect2 Rect)>();
        async Task Present()
        {
            world.Step();
            var snap = world.CreateSnapshotForPlayer(1);
            snapshotField.SetValue(sim, snap);
            ulong hash = world.ComputeStateHash();
            sim._Process(0);
            if (snap.Visibility is { } visibility) sim.GetNode<FogOverlay>("FogOverlay").Advance(visibility, 1f);
            await Frames(4);
            Check(world.ComputeStateHash() == hash, "presentation did not change simulation");
        }
        async Task Inspect(string phase, bool capture = false)
        {
            for (int t = 0; t < Tabs.Length; t++)
            {
                GetViewport().PushInput(new InputEventKey { Keycode = TabKeys[t], Pressed = true }, true);
                GetViewport().PushInput(new InputEventKey { Keycode = TabKeys[t], Pressed = false }, true);
                await Frames();
                scroll.ScrollVertical = 0;
                await Frames();
                var cards = grid.GetChildren().OfType<Control>()
                    .Select(w => w.GetChildren().OfType<Button>().Single()).ToArray();
                var names = cards.Select(c => c.Text.Split('\n')[0]).ToArray();
                Check(names.SequenceEqual(Expected[t]), $"{phase} {Tabs[t]} fixed early-tech order: {string.Join(", ", names)}");
                if (cards.Length > 0)
                {
                    float needed = 2 * cards.Max(c => c.Size.Y) + grid.GetThemeConstant("v_separation");
                    Check(scroll.Size.Y + 1 >= needed, $"{phase} {Tabs[t]} two full rows capacity {scroll.Size.Y:F1} >= {needed:F1}");
                    for (int i = 0; i < cards.Length; i++)
                    {
                        var card = cards[i];
                        var name = names[i];
                        var badge = card.GetNode<Label>("CardHotkey/Key").Text;
                        var rect = card.GetGlobalRect();
                        Check(badge == Keys[i], $"{phase} {name} badge {badge} at slot {i}");
                        if (phase == "start") baseline[name] = (badge, rect);
                        else Check(baseline.TryGetValue(name, out var before) && before == (badge, rect),
                            $"{phase} {name} unchanged key and rect {badge} {rect}");
                        if (i < 4)
                            Check(scroll.GetGlobalRect().Encloses(rect.Grow(-1)), $"{phase} {name} full first-two-row card");
                        var player = sim.CurrentSnapshot.GetPlayer(1)!;
                        var item = player.AvailableBuildings.Concat(player.AvailableUnits).Single(x => x.DisplayName == name);
                        var status = card.GetChildren().OfType<Label>().Single();
                        Check((status.Text == "LOCKED") == !item.IsUnlocked, $"{phase} {name} honest prerequisite state");
                    }
                }
                if (capture || phase == "start" && t == 0)
                    await Capture(phase + "-" + Tabs[t].ToString().ToLowerInvariant(), size);
            }
        }
        await Present();
        await Inspect("start");
        var plant = world.SpawnBuildingDirect(1, "power_plant", new Int2(5,8));
        await Present(); await Inspect("power");
        world.SpawnBuildingDirect(1, "refinery", new Int2(5,12));
        await Present(); await Inspect("refinery");
        world.SpawnBuildingDirect(1, "barracks", new Int2(10,13));
        await Present(); await Inspect("barracks");
        world.SpawnBuildingDirect(1, "war_factory", new Int2(15,13));
        await Present(); await Inspect("factory");
        world.SpawnBuildingDirect(1, "airfield", new Int2(19,13));
        await Present(); await Inspect("all", capture: true);
        world.EnqueueCommand(new SellBuildingCommand(1, plant.Id));
        await Present();
        Check(sim.CurrentSnapshot.GetPlayer(1)!.IsLowPower, "real plant sale causes low power");
        await Inspect("power-lost");
        world.SpawnBuildingDirect(1, "power_plant", new Int2(5,8));
        await Present();
        await Inspect("power-restored");
        sim.QueueFree();
        await Frames(4);
    }
    private async void Run()
    {
        try
        {
            ProcessMode = ProcessModeEnum.Always;
            if (System.Environment.GetEnvironmentVariable("BB_D31_ISOLATED_SETTINGS") != "1")
                throw new InvalidOperationException("isolated settings directory required");
            string? selected = System.Environment.GetEnvironmentVariable("BB_D31_SIZE");
            var sizes = selected switch
            {
                null or "" => new[] { new Vector2I(1280,720), new Vector2I(1920,1080) },
                "1280x720" => [new Vector2I(1280,720)],
                "1920x1080" => [new Vector2I(1920,1080)],
                _ => throw new InvalidOperationException("Unexpected BB_D31_SIZE: " + selected)
            };
            foreach (var size in sizes) await RunSize(size);
            await SmokeSceneCleanup.Finish(this);
            if (_failures.Count != 0) throw new InvalidOperationException($"{_failures.Count} assertion failures; first: {_failures[0]}");
            GD.Print("BB-D31 CARD STABILITY SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError("BB-D31 SMOKE FAILED: " + e);
            GetTree().Quit(1);
        }
    }
}
