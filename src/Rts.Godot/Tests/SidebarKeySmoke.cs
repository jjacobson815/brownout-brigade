using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Actual viewport key and mouse events, same live card controls, exact queued commands/placement.</summary>
public partial class SidebarKeySmoke : Node
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly ProductionTab[] Tabs =
        [ProductionTab.Buildings, ProductionTab.Defenses, ProductionTab.Infantry, ProductionTab.Vehicles, ProductionTab.Aircraft];
    private static readonly Key[] TabKeys = [Key.F1, Key.F2, Key.F3, Key.F4, Key.F5];
    private static readonly Key[] Keys = [Key.Z, Key.X, Key.C, Key.V, Key.B, Key.N, Key.M, Key.Comma];
    private static readonly string[] Names = ["Z", "X", "C", "V", "B", "N", "M", ","];
    private static readonly string[][] FixedIds =
    [
        ["power_plant", "refinery", "barracks", "war_factory", "airfield"],
        ["pillbox", "gun_turret", "flak_turret"],
        ["infantry", "rocket_infantry"],
        ["harvester", "light_tank", "heavy_tank"],
        ["bomber"]
    ];
    private static TechItemSnapshot[] ExpectedCards(PlayerSnapshot player, int tab) =>
        FixedIds[tab].Select(id => player.AvailableBuildings.Concat(player.AvailableUnits)
            .Single(item => item.DefId == id && item.Tab == Tabs[tab])).ToArray();

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        GD.Print("PASS " + label);
    }
    public override void _Ready() => CallDeferred(nameof(Run));
    private async Task Frames(int n = 2)
    {
        for (int i = 0; i < n; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
    private async Task KeyPress(Key code, bool shift = false, Key label = Key.None, bool ctrl = false)
    {
        GetViewport().PushInput(new InputEventKey { Keycode = code, KeyLabel = label, Pressed = true,
            ShiftPressed = shift, CtrlPressed = ctrl }, true);
        await Frames();
        GetViewport().PushInput(new InputEventKey { Keycode = code, KeyLabel = label, Pressed = false,
            ShiftPressed = shift, CtrlPressed = ctrl }, true);
        await Frames();
    }
    private async Task Click(Vector2 p)
    {
        GetViewport().PushInput(new InputEventMouseMotion { Position = p, GlobalPosition = p }, true);
        await Frames();
        GetViewport().PushInput(new InputEventMouseButton { Position = p, GlobalPosition = p,
            ButtonIndex = MouseButton.Left, Pressed = true }, true);
        await Frames();
        GetViewport().PushInput(new InputEventMouseButton { Position = p, GlobalPosition = p,
            ButtonIndex = MouseButton.Left, Pressed = false }, true);
        await Frames();
    }
    private async Task Capture(string tag, Vector2I size)
    {
        string? folder = System.Environment.GetEnvironmentVariable("BB_D30_SCREENSHOTS");
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        // Keep real 3D for screenshots; the intervening input/layout checks only need UI.
        bool disabled = GetViewport().Disable3D;
        try
        {
            if (disabled)
            {
                GetViewport().Disable3D = false;
                await Frames(3);
            }
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = GetViewport().GetTexture().GetImage();
            Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"actual {tag} {size}");
            Check(image.SavePng(Path.Combine(folder, $"{tag}-{size.X}x{size.Y}.png")) == Error.Ok, "screenshot saved: " + tag);
        }
        finally { GetViewport().Disable3D = disabled; }
    }

    private async Task RunSize(Vector2I size)
    {
        if (DisplayServer.GetName() != "headless") GetWindow().Size = size;
        SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
        var sim = GD.Load<PackedScene>(SkirmishLaunch.MatchScene).Instantiate<SimDriver>();
        GetTree().Root.AddChild(sim);
        sim.SetProcess(false);
        sim.Audio.SetPaused(true);
        await Frames(4);
        GetViewport().Disable3D = true;
        var world = new SimWorld(sim.Rules, seed: 2026, mapWidth: 64, mapHeight: 64, playerIds: [1, 2]);
        typeof(SimDriver).GetField("_world", Private)!.SetValue(sim, world);
        var snapshotField = typeof(SimDriver).GetField("_snapshot", Private)!;
        world.SpawnBuildingDirect(1, "conyard", new Int2(8,8));
        world.SpawnBuildingDirect(2, "conyard", new Int2(50,50));
        var camera = sim.GetNode<OrthoCamera>("Camera3D");
        camera.SetProcess(false);
        camera.Size = 28;
        camera.FocusOnWorldPosition(new Vector3(15,0,15), setAsHome: false);
        var selector = sim.GetNode<BoxSelector>("BoxSelector");
        selector.SetProcess(false);
        var sidebar = sim.GetNode<SidebarUI>("Sidebar/SidebarPanel");
        var grid = (GridContainer)typeof(SidebarUI).GetField("_grid", Private)!.GetValue(sidebar)!;
        var pause = sim.GetNode<PauseOverlay>("PauseOverlay");
        Button Tab(string name) => sidebar.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(b => b.Text.Split('\n')[0] == name);
        Button[] Cards() => grid.GetChildren().OfType<Control>()
            .Select(w => w.GetChildren().OfType<Button>().Single()).ToArray();
        async Task Present(bool step = false)
        {
            if (step) world.Step();
            var snap = world.CreateSnapshotForPlayer(1);
            snapshotField.SetValue(sim, snap);
            ulong hash = world.ComputeStateHash();
            sim._Process(0);
            if (snap.Visibility is { } visibility) sim.GetNode<FogOverlay>("FogOverlay").Advance(visibility, 1f);
            await Frames(4);
            Check(world.ComputeStateHash() == hash, "sidebar renders without mutating Core");
        }
        (ISimCommand[] Commands, string? Placement) Take()
        {
            var commands = new List<ISimCommand>();
            world.CommandQueue.DrainInto(commands);
            var placing = sim.PlacingBuildingDefId;
            sim.CancelPlacementMode();
            return (commands.ToArray(), placing);
        }
        static bool Same((ISimCommand[] Commands, string? Placement) a, (ISimCommand[] Commands, string? Placement) b) =>
            a.Commands.SequenceEqual(b.Commands) && a.Placement == b.Placement;
        async Task FocusCard(Button card)
        {
            ((Control)card.GetParent()).GrabFocus();
            await Frames(3);
        }
        async Task Choose(int t)
        {
            await KeyPress(TabKeys[t]);
            Check(Tab(Tabs[t].ToString()).ButtonPressed && Tabs.Where((_, j) => j != t).All(x => !Tab(x.ToString()).ButtonPressed),
                $"{TabKeys[t]} selects exactly {Tabs[t]}");
        }

        await Present(step: true);
        // Baseline fails on F2 before any badge lookup.
        await Choose(1);
        await Choose(0);
        bool sawLocked = false, sawExpensive = false, sawFive = false, sawMissing = false;
        async Task EveryTab(bool funded)
        {
            for (int t = 0; t < Tabs.Length; t++)
            {
                await Choose(t);
                var player = sim.CurrentSnapshot.GetPlayer(1)!;
                var items = ExpectedCards(player, t);
                var cards = Cards();
                Check(cards.Length == items.Length && cards.Select(c => c.Text.Split('\n')[0]).SequenceEqual(items.Select(i => i.DisplayName)),
                    $"{Tabs[t]} actual grid matches own ordered catalog");
                // Capture all five open tabs and one locked example, not a mock screenshot.
                if (cards.Length > 0)
                {
                    await FocusCard(cards[0]);
                    GetViewport().GuiGetFocusOwner()?.ReleaseFocus();
                    await Frames(3);
                    if (!funded || t == 0) await Capture((funded ? "locked-" : "open-") + Tabs[t].ToString().ToLowerInvariant(), size);
                }

                for (int k = 0; k < Keys.Length; k++)
                {
                    if (k >= cards.Length)
                    {
                        await KeyPress(Keys[k]);
                        var empty = Take();
                        Check(empty.Commands.Length == 0 && empty.Placement is null, $"{Tabs[t]} absent card {Names[k]} no-op");
                        sawMissing = true;
                        continue;
                    }
                    var card = cards[k];
                    var item = items[k];
                    var badge = (Panel)card.GetNode("CardHotkey");
                    var badgeLabel = badge.GetNode<Label>("Key");
                    Check(badge.Visible && badgeLabel.Text == Names[k] && card.GetGlobalRect().Encloses(badge.GetGlobalRect()),
                        $"{Tabs[t]} {item.DefId} correct corner badge {Names[k]}");
                    Check(badge.GetGlobalRect().Encloses(badgeLabel.GetGlobalRect()) &&
                        badgeLabel.GetMinimumSize().X <= badge.Size.X && badgeLabel.GetMinimumSize().Y <= badge.Size.Y,
                        $"{Tabs[t]} {item.DefId} badge fits without clipping");
                    var status = card.GetChildren().OfType<Label>().Single();
                    if (!string.IsNullOrWhiteSpace(status.Text))
                        Check(badge.GetGlobalRect().End.X <= status.GetGlobalRect().GetCenter().X - status.GetMinimumSize().X / 2 + .5f,
                            $"{Tabs[t]} {item.DefId} badge does not cover status text");

                    await KeyPress(Keys[k]);
                    var keyboard = Take();
                    await FocusCard(card);
                    var clickPoint = card.GetGlobalRect().GetCenter();
                    Check(sidebar.GetGlobalRect().HasPoint(clickPoint) && GetViewport().GetVisibleRect().HasPoint(clickPoint),
                        $"{Tabs[t]} {item.DefId} actual visible card click point");
                    await Click(clickPoint);
                    var mouse = Take();
                    Check(Same(keyboard, mouse), $"{Tabs[t]} {Names[k]} equals actual mouse action for {item.DefId}");
                    if (item.IsUnlocked)
                    {
                        Check(mouse.Commands.Length == 1 && mouse.Commands[0] is QueueBuildCommand c &&
                            c.PlayerId == 1 && c.DefId == item.DefId && mouse.Placement is null, $"{item.DefId} exact queue command");
                        if (player.Credits < item.Cost) sawExpensive = true;
                    }
                    else
                    {
                        Check(mouse.Commands.Length == 0 && mouse.Placement is null, $"{item.DefId} locked no-op");
                        sawLocked = true;
                    }
                    await KeyPress(Keys[k], shift: true);
                    var shifted = Take();
                    int repeat = item.Tab is ProductionTab.Buildings or ProductionTab.Defenses ? 1 : 5;
                    Check(shifted.Commands.SequenceEqual(Enumerable.Range(0, repeat).SelectMany(_ => mouse.Commands)) &&
                        shifted.Placement == mouse.Placement, $"{item.DefId} Shift equals {repeat} clicks (unit batch only)");
                    if (repeat == 5 && shifted.Commands.Length == 5) sawFive = true;
                }
            }
        }

        await EveryTab(funded: true);
        // Real setup unlocks all categories; the same actual controls cannot lie about insufficient credits.
        world.SpawnBuildingDirect(1, "power_plant", new Int2(5,8));
        world.SpawnBuildingDirect(1, "refinery", new Int2(5,12));
        world.SpawnBuildingDirect(1, "barracks", new Int2(10,13));
        world.SpawnBuildingDirect(1, "war_factory", new Int2(15,13));
        world.SpawnBuildingDirect(1, "airfield", new Int2(19,13));
        world.SpawnBuildingDirect(2, "barracks", new Int2(20,20));
        typeof(PlayerState).GetProperty(nameof(PlayerState.Credits))!.SetValue(world.GetPlayer(1), 0);
        await Present(step: true);
        await EveryTab(funded: false);
        Check(sawLocked && sawExpensive && sawFive && sawMissing, "locked, too expensive, batch and empty slots all exercised");

        // Label, rather than physical/Latin code, wins when both are supplied.
        await Choose(2);
        var firstInfantry = ExpectedCards(sim.CurrentSnapshot.GetPlayer(1)!, 2).First();
        await KeyPress(Key.X, label: Key.Z);
        Check(Take().Commands.Single() is QueueBuildCommand layoutCommand && layoutCommand.DefId == firstInfantry.DefId,
            "printed Z label controls mapping even when Keycode X");
        await KeyPress(Key.Z, ctrl: true);
        Check(Take().Commands.Length == 0, "Ctrl-modified card key ignored");
        await Choose(3);
        // Two real inputs in one frame must use the new tab rather than a stale Vehicles card.
        GetViewport().PushInput(new InputEventKey { Keycode = Key.F3, Pressed = true }, true);
        GetViewport().PushInput(new InputEventKey { Keycode = Key.Z, Pressed = true }, true);
        GetViewport().PushInput(new InputEventKey { Keycode = Key.F3, Pressed = false }, true);
        GetViewport().PushInput(new InputEventKey { Keycode = Key.Z, Pressed = false }, true);
        await Frames();
        Check(Tab("Infantry").ButtonPressed && Take().Commands.Single() is QueueBuildCommand immediate &&
            immediate.DefId == firstInfantry.DefId, "same-frame tab then card key uses newly visible catalog");
        // No drain: a real accepted queue step stalls for lack of credits, exactly like an ordinary click.
        await KeyPress(Key.Z);
        await Present(step: true);
        Check(world.GetPlayer(1).InfantryQueue.Active?.IsPausedNoCredits == true, "too-expensive key obeys drip-spend queue pause");
        world.EnqueueCommand(new CancelBuildCommand(1, firstInfantry.DefId));
        world.Step();

        // Completely finished structures enter placement (never queue an extra one with Shift).
        typeof(PlayerState).GetProperty(nameof(PlayerState.Credits))!.SetValue(world.GetPlayer(1), 10000);
        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        world.EnqueueCommand(new QueueBuildCommand(1, "pillbox"));
        for (int i = 0; i < 1200 && !(world.GetPlayer(1).BuildingQueue.Active?.IsReady == true &&
            world.GetPlayer(1).DefenseQueue.Active?.IsReady == true); i++) world.Step();
        await Present();
        for (int t = 0; t < 2; t++)
        {
            await Choose(t);
            string readyId = t == 0 ? "power_plant" : "pillbox";
            var player = sim.CurrentSnapshot.GetPlayer(1)!;
            var ordered = ExpectedCards(player, t);
            int k = Array.FindIndex(ordered, i => i.DefId == readyId);
            Check(k >= 0 && k < Keys.Length, $"{readyId} has actual card key");
            var card = Cards()[k];
            await KeyPress(Keys[k]);
            var key = Take();
            await FocusCard(card);
            await Click(card.GetGlobalRect().GetCenter());
            var click = Take();
            Check(Same(key, click) && key.Placement == readyId && key.Commands.Length == 0, $"{readyId} ready key enters identical placement mode");
            await KeyPress(Keys[k], shift: true);
            Check(Same(Take(), click), $"{readyId} Shift does not queue five structures");
            if (t == 0)
            {
                await KeyPress(Keys[k]);
                await Present();
                await Capture("ready-placement", size);
                Take();
            }
        }

        // H cycles real selected living own producers and centers, skipping enemy and sold buildings.
        var producers = sim.CurrentSnapshot.Buildings.Where(b => b.OwnerId == 1 && b.IsProducer).OrderBy(b => b.Id).ToArray();
        Check(producers.Length >= 3 && sim.CurrentSnapshot.Buildings.Any(b => b.OwnerId != 1 && b.IsProducer && !b.IsRemembered),
            "three own and a visible enemy production building in real fixture");
        foreach (var producer in producers.Append(producers[0]))
        {
            await KeyPress(Key.H);
            var focus = (Vector3)typeof(OrthoCamera).GetField("_focusPoint", Private)!.GetValue(camera)!;
            var center = new Vector3(producer.OriginTile.X + producer.Footprint.X / 2f, 0, producer.OriginTile.Y + producer.Footprint.Y / 2f);
            Check(sim.SelectedBuilding?.Id == producer.Id && focus.DistanceTo(center) < .01f && Take().Commands.Length == 0,
                "H selects and centers own producer " + producer.DefId);
        }

        world.EnqueueCommand(new SellBuildingCommand(1, producers[1].Id));
        await Present(step: true);
        Check(world.GetBuilding(producers[1].Id) is null, "producer actually sold");
        await KeyPress(Key.H);
        Check(sim.SelectedBuilding?.Id == producers[2].Id, "H skips sold producer and enemy");

        // Menu and reference pages consume none of these production actions. Exercise actual viewport input while paused.
        await Choose(0);
        int selectedBuilding = sim.SelectedBuilding?.Id ?? -1;
        sim.OpenPauseMenu();
        await Frames();
        Check(pause.Visible && GetTree().Paused, "actual pause menu open");
        async Task BlockedKeys(string phase)
        {
            foreach (var k in TabKeys.Concat(Keys).Append(Key.H)) await KeyPress(k);
            var result = Take();
            Check(result.Commands.Length == 0 && result.Placement is null && Tab("Buildings").ButtonPressed &&
                (sim.SelectedBuilding?.Id ?? -1) == selectedBuilding, phase + " all production keys ignored");
        }
        await BlockedKeys("pause menu");
        foreach (string page in new[] { "Controls", "Settings", "FieldGuide" })
        {
            var open = (Button)pause.FindChild(page, true, false)!;
            await Click(open.GetGlobalRect().GetCenter());
            await Frames();
            await BlockedKeys(page + " page");
            await KeyPress(Key.Escape);
            await Frames();
            Check(pause.Visible && GetTree().Paused, page + " closed back to pause");
        }
        await KeyPress(Key.Escape);
        await Frames();
        Check(!pause.Visible && !GetTree().Paused, "live game resumed");
        sim.QueueFree();
        await Frames(4);
        GetViewport().Disable3D = false;
    }

    private async void Run()
    {
        try
        {
            ProcessMode = ProcessModeEnum.Always;
            // Shard real software-renderer CI by resolution, with the same full assertions per shard.
            // No selector means both resolutions, as in the native smoke.
            string? requestedSize = System.Environment.GetEnvironmentVariable("BB_D30_SIZE");
            var sizes = requestedSize switch
            {
                null or "" => new[] { new Vector2I(1280,720), new Vector2I(1920,1080) },
                "1280x720" => new[] { new Vector2I(1280,720) },
                "1920x1080" => new[] { new Vector2I(1920,1080) },
                _ => throw new InvalidOperationException("Unexpected BB_D30_SIZE: " + requestedSize)
            };
            foreach (var size in sizes) await RunSize(size);
            await SmokeSceneCleanup.Finish(this);
            GD.Print("BB-D30 SIDEBAR KEYS SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D30 SMOKE FAILED: {e}");
            GetTree().Paused = false;
            GetTree().Quit(1);
        }
    }
}
