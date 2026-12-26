using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using System.Diagnostics;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>
/// Reproducible 1920x1080 real-GPU frame-time benchmark (AG04):
/// 1) switchyard quiet base (seed 1001)
/// 2) proving_ground 100 units (seed 1002)
/// 3) gridiron_basin 300 units fighting while zoomed out (seed 1003)
/// Also supports --soak-seconds N for long-run memory measurement.
/// </summary>
public partial class Ag04PerfBench : Node
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Vector2I TargetSize = new(1920, 1080);

    public override void _Ready() => CallDeferred(nameof(Run));

    private async Task Frames(int count = 1)
    {
        for (int i = 0; i < count; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static SimWorld World(SimDriver sim) =>
        (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(sim)!;

    private static void RefreshSnapshot(SimDriver sim, SimWorld world) =>
        typeof(SimDriver).GetField("_snapshot", Private)!.SetValue(sim, world.CreateSnapshotForPlayer(1));

    private async Task<SimDriver> CreateMatch(string mapId, ulong seed, bool disableOpponent = false)
    {
        SkirmishLaunch.Select(new SkirmishChoice(mapId, "normal", seed));
        var sim = GD.Load<PackedScene>(SkirmishLaunch.MatchScene).Instantiate<SimDriver>();
        GetTree().Root.AddChild(sim);
        sim.SetProcess(false);
        sim.Audio.SetPaused(true);
        sim.SetMatchSpeed(MatchSpeed.Normal, remember: false);
        if (disableOpponent)
            typeof(SimDriver).GetField("_opponent", Private)!.SetValue(sim, null);
        await Frames(2);
        return sim;
    }

    private static void SpawnGrid(SimWorld world, int ownerId, int count, int startX, int startY, int cols, string[] defs)
    {
        int placed = 0;
        for (int i = 0; placed < count && i < cols * 40; i++)
        {
            var tile = new Int2(startX + i % cols, startY + i / cols);
            if (!world.Map.InBounds(tile) || world.Map.IsTerrainBlocked(tile)) continue;
            if (world.Buildings.Any(b =>
            {
                var fp = world.Rules.GetBuilding(b.DefId).Footprint;
                return tile.X >= b.OriginTile.X && tile.X < b.OriginTile.X + fp.X &&
                       tile.Y >= b.OriginTile.Y && tile.Y < b.OriginTile.Y + fp.Y;
            }))
                continue;
            world.SpawnUnitDirect(ownerId, defs[placed % defs.Length], tile);
            placed++;
        }
    }

    private async Task MeasureScenario(
        string name,
        string mapId,
        ulong seed,
        Vector3 cameraFocus,
        float cameraZoom,
        Action<SimDriver, SimWorld> setup,
        int warmupTicks,
        int sampleFrames,
        string? screenshotDir)
    {
        var sim = await CreateMatch(mapId, seed, disableOpponent: name != "quiet_base");
        var world = World(sim);
        setup(sim, world);
        RefreshSnapshot(sim, world);

        var camera = sim.GetNode<OrthoCamera>("Camera3D");
        camera.SetProcess(false);
        camera.Size = cameraZoom;
        typeof(OrthoCamera).GetField("_targetSize", Private)!.SetValue(camera, cameraZoom);
        camera.FocusOnWorldPosition(cameraFocus, setAsHome: false);

        // Advance an identical deterministic number of simulation ticks before sampling so
        // before/after runs always measure the exact same combat state regardless of frame rate.
        for (int t = 0; t < warmupTicks; t++)
            sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
        await Frames(12);

        int unitsStart = world.Units.Count;
        int buildingsStart = world.Buildings.Count;
        sim.SetProcess(true);

        var frameMs = new List<double>(sampleFrames);
        var processMs = new List<double>(sampleFrames);
        double drawCallsSum = 0, primitivesSum = 0;
        int startTick = world.CurrentTick;
        int attackEvents = 0;

        for (int i = 0; i < sampleFrames; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            await Frames(1);
            double dtMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            frameMs.Add(dtMs);
            processMs.Add(Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000.0);
            drawCallsSum += Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame);
            primitivesSum += Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame);
            attackEvents += sim.CurrentSnapshot.RecentAttacks.Count;
        }

        if (!string.IsNullOrWhiteSpace(screenshotDir) && DisplayServer.GetName() != "headless")
        {
            Directory.CreateDirectory(screenshotDir);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var img = GetViewport().GetTexture().GetImage();
            img.SavePng(Path.Combine(screenshotDir, $"bench-{name}.png"));
        }

        int endTick = world.CurrentTick;
        int unitsEnd = world.Units.Count;
        double avgMs = frameMs.Average();
        double avgProcMs = processMs.Average();
        frameMs.Sort();
        double p50Ms = frameMs[frameMs.Count / 2];
        double p95Ms = frameMs[(int)System.Math.Ceiling(0.95 * frameMs.Count) - 1];
        double p99Ms = frameMs[(int)System.Math.Ceiling(0.99 * frameMs.Count) - 1];
        int worst1Count = System.Math.Max(1, (int)System.Math.Ceiling(frameMs.Count * 0.01));
        double worst1AvgMs = frameMs.Skip(frameMs.Count - worst1Count).Average();
        double maxMs = frameMs[^1];
        double staticMemMb = Performance.GetMonitor(Performance.Monitor.MemoryStatic) / (1024.0 * 1024.0);
        double managedMemMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
        double workingSetMb = Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0);
        double nodes = Performance.GetMonitor(Performance.Monitor.ObjectNodeCount);
        double objects = Performance.GetMonitor(Performance.Monitor.ObjectCount);
        double resources = Performance.GetMonitor(Performance.Monitor.ObjectResourceCount);

        GD.Print(
            $"AG04_BENCH scenario={name} map={mapId} seed={seed} zoom={cameraZoom:F0} " +
            $"unitsStart={unitsStart} unitsEnd={unitsEnd} buildingsStart={buildingsStart} " +
            $"frames={sampleFrames} ticks={endTick - startTick} attacks={attackEvents} " +
            $"avgMs={avgMs:F2} fps={1000.0 / avgMs:F1} p50Ms={p50Ms:F2} p95Ms={p95Ms:F2} p99Ms={p99Ms:F2} " +
            $"worst1PctAvgMs={worst1AvgMs:F2} worst1PctFps={1000.0 / worst1AvgMs:F1} maxMs={maxMs:F2} " +
            $"avgProcessMs={avgProcMs:F2} avgDrawCalls={drawCallsSum / sampleFrames:F1} avgPrimitives={primitivesSum / sampleFrames:F0} " +
            $"workingSetMB={workingSetMb:F1} staticMemMB={staticMemMb:F1} managedMemMB={managedMemMb:F1} " +
            $"nodes={nodes:F0} objects={objects:F0} resources={resources:F0}");

        sim.SetProcess(false);
        sim.QueueFree();
        await Frames(4);
    }

    private async Task VerifySeedHash(string mapId, ulong seed, int targetTicks)
    {
        var sim = await CreateMatch(mapId, seed, disableOpponent: false);
        var world = World(sim);
        for (int i = 0; i < targetTicks + 50 && world.CurrentTick < targetTicks; i++)
            sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
        GD.Print($"AG04_HASH map={mapId} seed={seed} tick={world.CurrentTick} hash={world.ComputeStateHash():X16}");
        sim.QueueFree();
        await Frames(3);
    }

    private async Task RunMemorySoak(int soakSeconds)
    {
        GD.Print($"AG04_SOAK_START durationSeconds={soakSeconds}");
        var sim = await CreateMatch("gridiron_basin", 1005, disableOpponent: false);
        var world = World(sim);
        var camera = sim.GetNode<OrthoCamera>("Camera3D");
        camera.SetProcess(false);
        camera.Size = 36f;
        typeof(OrthoCamera).GetField("_targetSize", Private)!.SetValue(camera, 36f);
        camera.FocusOnWorldPosition(new Vector3(48, 0, 48), setAsHome: false);
        // Add a second AI controlling player 1 so both sides actively build and fight for 20 minutes.
        var p1Profile = Rts.Core.AI.AiDatabase.LoadFromFile(Path.Combine(SkirmishLaunch.DataDirectory(), "ai.json")).GetProfile("normal");
        var p1Ai = new Rts.Core.AI.SkirmishAiController(1, sim.Rules, p1Profile, seed: 1009);
        sim.SetProcess(true);

        var sw = Stopwatch.StartNew();
        int nextLogSec = 0;
        int matchCount = 1;
        while (sw.Elapsed.TotalSeconds < soakSeconds)
        {
            if (world.Match.Phase != MatchPhase.Ended)
            {
                p1Ai.Think(world);
            }
            else
            {
                // Restart a fresh match automatically if one ends before 20 minutes.
                sim.SetProcess(false);
                sim.QueueFree();
                await Frames(4);
                matchCount++;
                sim = await CreateMatch("gridiron_basin", (ulong)(1005 + matchCount * 17), disableOpponent: false);
                world = World(sim);
                camera = sim.GetNode<OrthoCamera>("Camera3D");
                camera.SetProcess(false);
                camera.Size = 36f;
                typeof(OrthoCamera).GetField("_targetSize", Private)!.SetValue(camera, 36f);
                camera.FocusOnWorldPosition(new Vector3(48, 0, 48), setAsHome: false);
                p1Ai = new Rts.Core.AI.SkirmishAiController(1, sim.Rules, p1Profile, seed: (ulong)(1009 + matchCount * 17));
                sim.SetProcess(true);
            }

            int elapsed = (int)sw.Elapsed.TotalSeconds;
            if (elapsed >= nextLogSec)
            {
                var proc = Process.GetCurrentProcess();
                proc.Refresh();
                GD.Print(
                    $"AG04_SOAK_SAMPLE sec={elapsed} matches={matchCount} tick={world.CurrentTick} " +
                    $"units={world.Units.Count} buildings={world.Buildings.Count} " +
                    $"workingSetMB={proc.WorkingSet64 / (1024.0 * 1024.0):F1} " +
                    $"privateMB={proc.PrivateMemorySize64 / (1024.0 * 1024.0):F1} " +
                    $"managedMB={GC.GetTotalMemory(false) / (1024.0 * 1024.0):F1} " +
                    $"staticMemMB={Performance.GetMonitor(Performance.Monitor.MemoryStatic) / (1024.0 * 1024.0):F1} " +
                    $"nodes={Performance.GetMonitor(Performance.Monitor.ObjectNodeCount):F0} " +
                    $"objects={Performance.GetMonitor(Performance.Monitor.ObjectCount):F0} " +
                    $"resources={Performance.GetMonitor(Performance.Monitor.ObjectResourceCount):F0}");
                nextLogSec += 60;
            }
            await Frames(1);
        }

        var finalProc = Process.GetCurrentProcess();
        finalProc.Refresh();
        GD.Print(
            $"AG04_SOAK_END sec={(int)sw.Elapsed.TotalSeconds} matches={matchCount} tick={world.CurrentTick} " +
            $"workingSetMB={finalProc.WorkingSet64 / (1024.0 * 1024.0):F1} " +
            $"privateMB={finalProc.PrivateMemorySize64 / (1024.0 * 1024.0):F1} " +
            $"managedMB={GC.GetTotalMemory(false) / (1024.0 * 1024.0):F1} " +
            $"staticMemMB={Performance.GetMonitor(Performance.Monitor.MemoryStatic) / (1024.0 * 1024.0):F1} " +
            $"nodes={Performance.GetMonitor(Performance.Monitor.ObjectNodeCount):F0} " +
            $"objects={Performance.GetMonitor(Performance.Monitor.ObjectCount):F0} " +
            $"resources={Performance.GetMonitor(Performance.Monitor.ObjectResourceCount):F0}");

        sim.SetProcess(false);
        sim.QueueFree();
        await Frames(4);
    }

    private async void Run()
    {
        try
        {
            ProcessMode = ProcessModeEnum.Always;
            GetTree().CurrentScene = null;

            if (DisplayServer.GetName() != "headless")
            {
                DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
                GetWindow().Size = TargetSize;
                await Frames(4);
            }

            string gpu = RenderingServer.GetVideoAdapterName();
            string vendor = RenderingServer.GetVideoAdapterVendor();
            var vpSize = GetViewport().GetVisibleRect().Size;
            GD.Print($"AG04_ENV display={DisplayServer.GetName()} gpu=\"{gpu}\" vendor=\"{vendor}\" viewport={vpSize.X:F0}x{vpSize.Y:F0} vsync={DisplayServer.WindowGetVsyncMode()}");

            string[] userArgs = OS.GetCmdlineUserArgs();
            int soakIdx = Array.IndexOf(userArgs, "--soak-seconds");
            if (soakIdx >= 0 && soakIdx + 1 < userArgs.Length && int.TryParse(userArgs[soakIdx + 1], out int soakSeconds))
            {
                await RunMemorySoak(soakSeconds);
                await SmokeSceneCleanup.Finish(this);
                GD.Print("AG04_SOAK_OK");
                GetTree().Quit();
                return;
            }

            string? screenshotDir = System.Environment.GetEnvironmentVariable("AG04_BENCH_SCREENSHOTS");

            // Scenario 1: Quiet base on Switchyard (48x48)
            await MeasureScenario(
                "quiet_base",
                "switchyard",
                1001,
                new Vector3(9.5f, 0f, 9.5f),
                24f,
                (sim, world) =>
                {
                    world.SpawnBuildingDirect(1, "power_plant", new Int2(9, 5));
                    world.SpawnBuildingDirect(1, "refinery", new Int2(9, 8));
                    world.SpawnBuildingDirect(1, "barracks", new Int2(5, 9));
                },
                warmupTicks: 20,
                sampleFrames: 240,
                screenshotDir);

            // Scenario 2: 100 units on Proving Ground (64x64)
            await MeasureScenario(
                "units_100",
                "proving_ground",
                1002,
                new Vector3(32f, 0f, 32f),
                32f,
                (sim, world) =>
                {
                    string[] defs = ["light_tank", "infantry", "heavy_tank", "rocket_infantry", "light_tank"];
                    int existingP1 = world.Units.Count(u => u.OwnerId == 1);
                    int existingP2 = world.Units.Count(u => u.OwnerId == 2);
                    SpawnGrid(world, 1, System.Math.Max(0, 50 - existingP1), 19, 25, 6, defs);
                    SpawnGrid(world, 2, System.Math.Max(0, 50 - existingP2), 37, 25, 6, defs);
                    var p1 = world.Units.Where(u => u.OwnerId == 1 && u.Aircraft is null).Select(u => u.Id).ToArray();
                    var p2 = world.Units.Where(u => u.OwnerId == 2 && u.Aircraft is null).Select(u => u.Id).ToArray();
                    sim.SubmitCommand(new AttackMoveCommand(1, p1, new Int2(38, 32)));
                    world.EnqueueCommand(new AttackMoveCommand(2, p2, new Int2(24, 32)));
                },
                warmupTicks: 40,
                sampleFrames: 240,
                screenshotDir);

            // Scenario 3: 300 units fighting while zoomed out on Gridiron Basin (96x96)
            await MeasureScenario(
                "units_300_zoomed_out",
                "gridiron_basin",
                1003,
                new Vector3(47f, 0f, 34f),
                48f,
                (sim, world) =>
                {
                    string[] defs = ["light_tank", "infantry", "heavy_tank", "rocket_infantry", "infantry", "light_tank"];
                    SpawnGrid(world, 1, 150, 26, 27, 12, defs);
                    SpawnGrid(world, 2, 150, 54, 27, 12, defs);
                    var p1 = world.Units.Where(u => u.OwnerId == 1).Select(u => u.Id).ToArray();
                    var p2 = world.Units.Where(u => u.OwnerId == 2).Select(u => u.Id).ToArray();
                    sim.SubmitCommand(new AttackMoveCommand(1, p1, new Int2(58, 34)));
                    world.EnqueueCommand(new AttackMoveCommand(2, p2, new Int2(34, 34)));
                },
                warmupTicks: 120,
                sampleFrames: 240,
                screenshotDir);

            // Deterministic match verification for all three maps/seeds
            await VerifySeedHash("switchyard", 1001, 1000);
            await VerifySeedHash("proving_ground", 1002, 1000);
            await VerifySeedHash("gridiron_basin", 1003, 1000);

            await SmokeSceneCleanup.Finish(this);
            GD.Print("AG04_BENCH_OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"AG04_BENCH FAILED: {e}");
            GetTree().Quit(1);
        }
    }
}
