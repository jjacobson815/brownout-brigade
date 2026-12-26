using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.World;
using System.Collections;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Real Core power/sale/combat transitions drive the actual sidebar and local building signs.</summary>
public partial class LowPowerSmoke : Node
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        GD.Print($"PASS {label}");
    }
    public override void _Ready() => CallDeferred(nameof(Run));
    private async Task Frames(int n = 3)
    {
        for (int i = 0; i < n; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
    private async Task Capture(string tag, Vector2I size)
    {
        string? path = System.Environment.GetEnvironmentVariable("BB_D27_SCREENSHOTS");
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(path)) return;
        Directory.CreateDirectory(path);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var image = GetViewport().GetTexture().GetImage();
        Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"actual {tag} {size}");
        Check(image.SavePng(Path.Combine(path, $"{tag}-{size.X}x{size.Y}.png")) == Error.Ok, "screenshot saved: " + tag);
    }
    private static Label3D Status(SimDriver sim, int id)
    {
        var views = (IDictionary)typeof(SimDriver).GetField("_buildingVisuals", Private)!.GetValue(sim)!;
        var visual = views[id] ?? throw new InvalidOperationException("missing visible building " + id);
        return (Label3D)visual.GetType().GetProperty("StatusLabel")!.GetValue(visual)!;
    }
    private async Task Present(SimDriver sim, SimSnapshot snapshot)
    {
        typeof(SimDriver).GetField("_snapshot", Private)!.SetValue(sim, snapshot);
        sim._Process(0);
        if (snapshot.Visibility is { } visibility)
            sim.GetNode<FogOverlay>("FogOverlay").Advance(visibility, 1f);
        await Frames();
    }

    private async Task RunSize(Vector2I size)
    {
        if (DisplayServer.GetName() != "headless") GetWindow().Size = size;
        SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
        var sim = GD.Load<PackedScene>(SkirmishLaunch.MatchScene).Instantiate<SimDriver>();
        GetTree().Root.AddChild(sim);
        sim.SetProcess(false);
        sim.Audio.SetPaused(true);
        await Frames();
        // Controlled deterministic world in the real rendered match. No production Core logic is mocked.
        var world = new SimWorld(sim.Rules, seed: 2026, mapWidth: 64, mapHeight: 64, playerIds: [1,2]);
        typeof(SimDriver).GetField("_world", Private)!.SetValue(sim, world);
        world.SpawnBuildingDirect(1, "conyard", new Int2(8,8));
        world.SpawnBuildingDirect(2, "conyard", new Int2(50,50));
        var sidebar = sim.GetNode<SidebarUI>("Sidebar/SidebarPanel");
        var warning = (Label)sidebar.FindChild("PowerWarning", true, false)!;
        Check(warning is not null, "sidebar contains power explanation");
        var camera = sim.GetNode<OrthoCamera>("Camera3D");
        camera.SetProcess(false);
        camera.FocusOnWorldPosition(new Vector3(10.5f, 0, 10.5f), setAsHome: false);
        camera.Size = 24;
        await Present(sim, world.CreateSnapshotForPlayer(1));
        Check(!warning!.Visible && warning.Text.Length == 0, "no deficit warning for 0/0 power");

        var plant = world.SpawnBuildingDirect(1, "power_plant", new Int2(5,8));
        var gun = world.SpawnBuildingDirect(1, "gun_turret", new Int2(14,10));
        var flak = world.SpawnBuildingDirect(1, "flak_turret", new Int2(14,13));
        var pillbox = world.SpawnBuildingDirect(1, "pillbox", new Int2(13,15));
        world.SpawnBuildingDirect(1, "barracks", new Int2(9,13));
        var enemy = world.SpawnBuildingDirect(2, "gun_turret", new Int2(18,13));
        await Present(sim, world.CreateSnapshotForPlayer(1));

        async Task Verify(bool low, string label)
        {
            var snap = world.CreateSnapshotForPlayer(1);
            ulong hash = world.ComputeStateHash();
            await Present(sim, snap);
            var own = snap.GetPlayer(1)!;
            Check(own.IsLowPower == low && warning!.Visible == low, label + " actual deficit and warning agree");
            if (low)
            {
                int shortfall = own.PowerConsumed - own.PowerProduced;
                Check(shortfall > 0 && warning.Text.Contains($"Power short {shortfall}") &&
                    warning.Text.Contains($"Base build speed {sim.Rules.Sim.LowPowerBuildSpeedPct}%") &&
                    warning.Text.Contains("Powered defenses off"), label + " exact rules and shortfall text");
                if (DisplayServer.GetName() != "headless")
                {
                    Check(sidebar.GetGlobalRect().Encloses(warning.GetGlobalRect()) &&
                        GetViewport().GetVisibleRect().Encloses(warning.GetGlobalRect()), label + " warning fits actual viewport/sidebar");
                    Check(warning.GetLineCount() <= 3 && warning.GetVisibleLineCount() == warning.GetLineCount(), label + " all warning lines visible");
                }
            }
            else Check(warning.Text.Length == 0, label + " warning clears");
            foreach (var turret in new[] { gun, flak })
            {
                var b = snap.Buildings.Single(b => b.Id == turret.Id);
                Check(b.IsWeaponOnline != low && Status(sim, b.Id).Text == (low ? "NO POWER" : ""), label + " owned " + b.DefId + " sign matches Core");
            }
            Check(snap.Buildings.Single(b => b.Id == pillbox.Id).IsWeaponOnline && Status(sim, pillbox.Id).Text.Length == 0,
                label + " unpowered pillbox stays online with no sign");
            Check(snap.Buildings.Any(b => b.Id == enemy.Id && !b.IsRemembered) && Status(sim, enemy.Id).Text.Length == 0,
                label + " visible enemy defense never marked");
            Check(world.ComputeStateHash() == hash, label + " UI rendering does not change Core state");
        }

        Rect2[] ControlsAtPower()
        {
            var buttons = sidebar.FindChildren("*", "Button", true, false).OfType<Button>().ToArray();
            var tabs = buttons.Where(b => b.Text.Split('\n')[0] is "Buildings" or "Defenses" or "Infantry" or "Vehicles" or "Aircraft")
                .Select(b => b.GetGlobalRect());
            // Selling the only plant can genuinely reorder unlocked vs locked cards; test the fixed first grid slot,
            // not the identity reordered by tech prerequisites.
            var firstCard = buttons.Where(b => b.Text.Contains("\n$")).OrderBy(b => b.GlobalPosition.Y).ThenBy(b => b.GlobalPosition.X).First();
            return tabs.Append(firstCard.GetGlobalRect()).ToArray();
        }
        await Verify(false, "initial powered");
        Rect2[] poweredLayout = ControlsAtPower();
        Check(poweredLayout.Length == 6, "five tabs and first production card slot captured");
        GD.Print($"POWER LAYOUT powered: first tab {poweredLayout[0]}, first card {poweredLayout[^1]}");
        void StableLayout(string phase)
        {
            Rect2[] actual = ControlsAtPower();
            GD.Print($"POWER LAYOUT {phase}: first tab {actual[0]}, first card {actual[^1]}");
            Check(actual.SequenceEqual(poweredLayout), phase + " does not move tabs or first production card slot");
        }
        await Capture("powered", size);
        // First shortage: actual sell command and recalculation, no manual power value.
        world.EnqueueCommand(new SellBuildingCommand(1, plant.Id));
        world.Step();
        Check(world.GetBuilding(plant.Id) is null && !world.LastTickDestructions.Any(d => d.EntityId == plant.Id), "plant actually sold, not a destruction");
        await Verify(true, "sold plant");
        StableLayout("power shortage");
        await Capture("sold-low", size);
        // Read-only view fixture: preserve existing repair sign while an armed building is offline.
        var view = world.CreateSnapshotForPlayer(1);
        await Present(sim, view with { Buildings = view.Buildings.Select(b => b.Id == gun.Id ? b with { IsRepairing = true } : b).ToArray() });
        Check(Status(sim, gun.Id).Text == "NO POWER · REPAIRING", "offline sign coexists with repairing");
        await Present(sim, view with { Buildings = view.Buildings.Select(b => b.Id == gun.Id ? b with { IsRepairing = true, IsRepairPausedNoCredits = true } : b).ToArray() });
        Check(Status(sim, gun.Id).Text == "NO POWER · REPAIR: NO $", "offline sign coexists with no-credit repair");
        // The rule is an actual queue step: prove its value, not a guessed percentage.
        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        world.Step();
        var production = world.GetPlayer(1).BuildingQueue.Active!;
        Check(production.Progress == sim.Rules.Sim.LowPowerBuildSpeedPct, "actual low-power structure progress uses displayed base rate");
        plant = world.SpawnBuildingDirect(1, "power_plant", new Int2(5,8));
        int before = production.Progress;
        world.Step();
        Check(production.Progress - before == 100, "powered structure progress returns to normal base rate");
        await Verify(false, "restored after sale");
        StableLayout("restored power");
        // Second shortage: actual enemy attack commands and damage until destroyed. Own defenses are far from attackers.
        var attackA = world.SpawnUnitDirect(2, "heavy_tank", new Int2(2,8));
        var attackB = world.SpawnUnitDirect(2, "heavy_tank", new Int2(3,10));
        world.Step();
        world.EnqueueCommand(new AttackTargetCommand(2, [attackA.Id, attackB.Id], plant.Id));
        bool destroyed = false;
        for (int i = 0; i < 600 && world.GetBuilding(plant.Id) is not null; i++)
        {
            world.Step();
            destroyed |= world.LastTickDestructions.Any(d => d.EntityId == plant.Id && d.IsBuilding);
        }
        Check(destroyed && world.GetBuilding(plant.Id) is null, "actual enemy attack destroys plant; destruction event observed");
        await Verify(true, "destroyed plant");
        StableLayout("destroyed plant");
        await Capture("destroyed-low", size);
        world.SpawnBuildingDirect(1, "power_plant", new Int2(5,8));
        await Verify(false, "restored after destruction");
        StableLayout("second restoration");
        await Capture("restored", size);
        sim.QueueFree();
        await Frames(4);
    }

    private async void Run()
    {
        try
        {
            ProcessMode = ProcessModeEnum.Always;
            foreach (var size in new[] { new Vector2I(1280,720), new Vector2I(1920,1080) }) await RunSize(size);
            await SmokeSceneCleanup.Finish(this);
            GD.Print("BB-D27 LOW POWER SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D27 SMOKE FAILED: {e}");
            GetTree().Quit(1);
        }
    }
}
