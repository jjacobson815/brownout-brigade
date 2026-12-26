using Godot;
using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Enumerate actual catalog entries and queue states, then exercise hover/focus on rendered controls.</summary>
public partial class SidebarExplanationSmoke : Node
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
    private static PlayerSnapshot WithQueue(PlayerSnapshot p, ProductionQueueSnapshot q) => q.Tab switch
    {
        ProductionTab.Buildings => p with { BuildingQueue = q },
        ProductionTab.Defenses => p with { DefenseQueue = q },
        ProductionTab.Infantry => p with { InfantryQueue = q },
        ProductionTab.Aircraft => p with { AircraftQueue = q },
        _ => p with { VehicleQueue = q }
    };

    private static void CheckCatalog(RulesDatabase rules)
    {
        var empty = new SimWorld(rules, mapWidth: 64, mapHeight: 64, playerIds: [1, 2]);
        empty.SpawnBuildingDirect(2, "conyard", new Int2(55, 55));
        var locked = empty.CreateSnapshotForPlayer(1);
        var lockedPlayer = locked.GetPlayer(1)!;
        var lockedItems = lockedPlayer.AvailableBuildings.Concat(lockedPlayer.AvailableUnits).ToArray();
        Check(lockedItems.All(x => !x.IsUnlocked), "all catalog items genuinely locked with no own buildings");
        for (int i = 0; i < rules.BuildingIds.Count; i++)
        {
            string id = rules.BuildingIds[i];
            empty.SpawnBuildingDirect(1, id, new Int2(3 + (i % 4) * 9, 3 + (i / 4) * 9), spawnAttachedUnit: false);
        }
        var ready = empty.CreateSnapshotForPlayer(1);
        var player = ready.GetPlayer(1)!;
        Check(player.AvailableBuildings.Concat(player.AvailableUnits).All(x => x.IsUnlocked), "all entries unlocked with their actual own structures");
        foreach (var item in player.AvailableBuildings.Concat(player.AvailableUnits))
        {
            var desc = SidebarCardInfo.Description(rules, item);
            Check(desc.Contains(item.DisplayName) && desc.Contains("credits") && desc.Contains("to build") &&
                  desc.Contains("Power:") && desc.Split('\n').Length == 4, item.DefId + " live cost build time power and field-guide line");
            if (item.Power < 0)
                Check(desc.Contains("(uses power)") && !desc.Contains("(consumes power)"), item.DefId + " uses power wording");
            var lockedItem = lockedItems.Single(x => x.DefId == item.DefId);
            Check(SidebarCardInfo.State(rules, locked, lockedPlayer, lockedItem).StartsWith("Needs "), item.DefId + " exact missing owned producer or prerequisites");
            var openPlayer = player with { Credits = 5000, IsLowPower = false, AircraftCount = 0, AircraftPads = 8 };
            var q = SidebarCardInfo.Queue(openPlayer, item.Tab);
            Check(SidebarCardInfo.State(rules, ready, openPlayer, item).StartsWith("Available"), item.DefId + " available");
            Check(SidebarCardInfo.State(rules, ready, openPlayer with { Credits = 0 }, item).StartsWith("Can queue"), item.DefId + " zero credits does not falsely block queueing");
            Check(SidebarCardInfo.State(rules, ready, openPlayer with { IsLowPower = true }, item).Contains("low power"), item.DefId + " power warning");
            var active = WithQueue(openPlayer, q with { ActiveDefId = item.DefId, ProgressPct = 25 });
            Check(SidebarCardInfo.State(rules, ready, active, item).StartsWith(item.Tab is ProductionTab.Buildings or ProductionTab.Defenses ? "Building in progress" : "Queued"), item.DefId + " in-progress state");
            var paused = WithQueue(openPlayer, q with { ActiveDefId = item.DefId, IsPausedNoCredits = true });
            Check(SidebarCardInfo.State(rules, ready, paused, item).StartsWith("Not enough credits"), item.DefId + " actual paused for credits");
            if (item.Tab is ProductionTab.Buildings or ProductionTab.Defenses)
            {
                var place = WithQueue(openPlayer, q with { ActiveDefId = item.DefId, IsReady = true });
                Check(SidebarCardInfo.State(rules, ready, place, item).StartsWith("Ready"), item.DefId + " ready to place");
                var other = player.AvailableBuildings.First(x => x.Tab == item.Tab && x.DefId != item.DefId);
                var busy = WithQueue(openPlayer, q with { ActiveDefId = other.DefId });
                Check(SidebarCardInfo.State(rules, ready, busy, item).Contains(other.DisplayName), item.DefId + " actual busy queue item name");
            }
            if (item.Tab == ProductionTab.Aircraft)
            {
                Check(SidebarCardInfo.State(rules, ready, openPlayer with { AircraftPads = 1, AircraftCount = 1 }, item).StartsWith("No free landing pad"), "all aircraft pads allocated");
                var reserved = WithQueue(openPlayer with { AircraftPads = 1 }, q with { ActiveDefId = item.DefId });
                Check(SidebarCardInfo.State(rules, ready, reserved, item).StartsWith("No free landing pad"), "queued aircraft reserves a pad");
                var waiting = WithQueue(openPlayer, q with { ActiveDefId = item.DefId, IsWaitingForPad = true });
                Check(SidebarCardInfo.State(rules, ready, waiting, item).Contains("completed unit is waiting"), "finished aircraft waits for pad");
            }
        }
        var infantry = lockedItems.Single(i => i.DefId == "infantry");
        Check(SidebarCardInfo.State(rules, locked, lockedPlayer, infantry).Contains("Barracks"), "rifle infantry identifies missing Barracks");
    }

    private async Task Key(Key key)
    {
        GetViewport().PushInput(new InputEventKey { Keycode = key, Pressed = true }, true);
        await Frames();
        GetViewport().PushInput(new InputEventKey { Keycode = key, Pressed = false }, true);
        await Frames();
    }
    private async Task Capture(string tag, Vector2I size)
    {
        string? dir = System.Environment.GetEnvironmentVariable("BB_D18_SCREENSHOTS");
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var image = GetViewport().GetTexture().GetImage();
        Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"actual {tag} {size}");
        Check(image.SavePng(Path.Combine(dir, $"{tag}-{size.X}x{size.Y}.png")) == Error.Ok, $"saved {tag}");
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
        var sidebar = sim.GetNode<SidebarUI>("Sidebar/SidebarPanel");
        var panel = sidebar.GetNode<PanelContainer>("SidebarExplanation");
        var text = panel.GetNode<Label>("SidebarExplanationText");
        Button Find(string name) => sidebar.FindChildren("*", "Button", true, false).OfType<Button>()
            .First(b => b.Text.Split('\n')[0] == name);
        async Task Focus(Button btn)
        {
            ((Control)btn.GetParent()).GrabFocus();
            await Frames(3);
            Check(panel.Visible && text.Text.Length > 0 && panel.GetGlobalRect().Position.X < sidebar.GlobalPosition.X,
                $"focus explains {btn.Text.Split('\n')[0]}");
            Check(GetViewport().GetVisibleRect().Encloses(panel.GetGlobalRect()) &&
                panel.GetGlobalRect().Encloses(text.GetGlobalRect()), "explanation fits viewport");
        }

        var build = Find("Power Plant");
        await Focus(build);
        Check(build.GetGlobalRect().End.Y <= sidebar.GetGlobalRect().End.Y, "unlocked Power Plant remains in scrollable sidebar");
        Check(text.Text.Contains("Power Plant") && text.Text.Contains("credits"), "actual focused Power Plant card live description");
        await Capture("available", size);
        var locked = Find("War Factory");
        await Focus(locked);
        Check(text.Text.Contains("Needs") && text.Text.Contains("Ore Refinery"), "actual locked War Factory explains missing Refinery");
        await Capture("locked", size);
        if (DisplayServer.GetName() != "headless")
        {
            await Focus(Find("Buildings"));
            Vector2 lockedPoint = locked.GetGlobalRect().GetCenter();
            GetViewport().PushInput(new InputEventMouseMotion { Position = lockedPoint, GlobalPosition = lockedPoint }, true);
            await Frames(4);
            Check(text.Text.Contains("War Factory") && text.Text.Contains("Ore Refinery"), "real hover shows locked card and prerequisite");
            await Capture("hover-locked", size);
            await Focus(locked); // Last keyboard focus should supersede prior hover.
        }
        var world = (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(sim)!;
        int before = world.CommandQueue.Count;
        await Key(Godot.Key.Enter);
        Check(world.CommandQueue.Count == before, "locked keyboard card cannot submit queue command");
        await Focus(build);
        await Key(Godot.Key.Enter);
        Check(world.CommandQueue.Count == before + 1, "available keyboard card submits single queue command");
        // Tab uses the real focus mechanism; Space must still be the camera-home command, not a build.
        var focus = GetViewport().GuiGetFocusOwner();
        await Key(Godot.Key.Tab);
        Check(GetViewport().GuiGetFocusOwner() is { } next && next != focus, "keyboard Tab changes actual focus");
        var camera = sim.GetNode<OrthoCamera>("Camera3D");
        camera.SetProcess(false); // Prevent unrelated edge-pan while testing the discrete keyboard action.
        var focusField = typeof(OrthoCamera).GetField("_focusPoint", Private)!;
        var homeField = typeof(OrthoCamera).GetField("_homeFocusPoint", Private)!;
        var home = (Vector3)homeField.GetValue(camera)!;
        camera.FocusOnWorldPosition(new Vector3(30, 0, 30), setAsHome: false);
        Check(!((Vector3)focusField.GetValue(camera)!).IsEqualApprox(home), "camera moved away from home");
        await Key(Godot.Key.Space);
        Check(world.CommandQueue.Count == before + 1, "camera Space does not submit an extra build");
        Check(((Vector3)focusField.GetValue(camera)!).IsEqualApprox(home), "Space still restores camera home with card focus");
        camera.FocusOnWorldPosition(new Vector3(30, 0, 30), setAsHome: false);
        await Key(Godot.Key.Home);
        Check(((Vector3)focusField.GetValue(camera)!).IsEqualApprox(home), "Home still centers Construction Yard with card focus");
        var arrowFocus = GetViewport().GuiGetFocusOwner();
        camera.SetProcess(true);
        Input.ParseInputEvent(new InputEventKey { Keycode = Godot.Key.Right, Pressed = true });
        await Frames(6);
        Input.ParseInputEvent(new InputEventKey { Keycode = Godot.Key.Right, Pressed = false });
        camera.SetProcess(false);
        Check(!((Vector3)focusField.GetValue(camera)!).IsEqualApprox(home), "arrow still pans camera with card focus");
        Check(GetViewport().GuiGetFocusOwner() == arrowFocus, "camera arrow does not move sidebar focus");
        if (DisplayServer.GetName() != "headless")
        {
            // Test actual pointer hover on a different tab without clicking or changing keyboard focus.
            var vehicles = Find("Vehicles");
            Vector2 point = vehicles.GetGlobalRect().GetCenter();
            GetViewport().PushInput(new InputEventMouseMotion { Position = point, GlobalPosition = point }, true);
            await Frames(4);
            Check(text.Text.StartsWith("Vehicles"), "actual pointer hover explains different button");
            await Capture("hover-tab", size);
        }

        foreach (var tab in new[] { "Buildings", "Defenses", "Infantry", "Vehicles", "Aircraft" })
        {
            var btn = Find(tab);
            await Focus(btn);
            await Key(Godot.Key.Enter);
            await Frames(4);
            var player = sim.CurrentSnapshot.GetPlayer(1)!;
            var items = player.AvailableBuildings.Concat(player.AvailableUnits)
                .Where(x => x.Tab.ToString() == tab).ToArray();
            foreach (var item in items)
            {
                var card = Find(item.DisplayName);
                await Focus(card);
                Check(text.Text.StartsWith(item.DisplayName), "actual card text: " + item.DefId);
            }
        }
        foreach (var tool in new[] { "Repair", "Sell", "Primary", "Full Screen (F11)" })
            await Focus(Find(tool));
        sim.QueueFree();
        await Frames();
    }

    private async void Run()
    {
        try
        {
            string data = SkirmishLaunch.DataDirectory();
            CheckCatalog(RulesDatabase.LoadFromFile(Path.Combine(data, "rules.json")));
            foreach (var size in new[] { new Vector2I(1280, 720), new Vector2I(1920, 1080) })
                await RunSize(size);
            await SmokeSceneCleanup.Finish(this);
            GD.Print("BB-D18 SIDEBAR EXPLANATION SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D18 SMOKE FAILED: {e}");
            GetTree().Quit(1);
        }
    }
}
