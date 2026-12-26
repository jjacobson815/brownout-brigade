using Rts.Core.AI;
using Rts.Core.Math;
using Rts.Core.Replay;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>
/// C11 tests proving that same-tick commands from different players execute identically regardless
/// of arrival order, while preserving single-player FIFO order and keeping computer matches identical.
/// </summary>
public sealed class SameTickCommandOrderTests
{
    private static SimWorld CreateBuildRaceWorld(RulesDatabase rules, ulong seed)
    {
        var world = new SimWorld(rules, seed: seed, mapWidth: 48, mapHeight: 48, 1, 2);
        SpawnBuildRaceBases(world);

        // Build a ready pillbox for both players so both can contest (20, 20) on the exact same tick.
        world.EnqueueCommand(new QueueBuildCommand(1, "pillbox"));
        world.EnqueueCommand(new QueueBuildCommand(2, "pillbox"));
        int buildTicks = rules.GetBuilding("pillbox").BuildTicks;
        world.Run(buildTicks + 5);

        Assert.True(world.GetPlayer(1).GetQueue(ProductionTab.Defenses).Active?.IsReady == true);
        Assert.True(world.GetPlayer(2).GetQueue(ProductionTab.Defenses).Active?.IsReady == true);
        return world;
    }

    private static void SpawnBuildRaceBases(SimWorld world)
    {
        // Place both ConYards within build radius of the shared contested tile (20, 20), with barracks so pillbox is unlocked.
        world.SpawnBuildingDirect(1, "conyard", new Int2(14, 18));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(11, 18));
        world.SpawnBuildingDirect(1, "barracks", new Int2(11, 21));

        world.SpawnBuildingDirect(2, "conyard", new Int2(23, 18));
        world.SpawnBuildingDirect(2, "power_plant", new Int2(27, 18));
        world.SpawnBuildingDirect(2, "barracks", new Int2(27, 21));
    }

    [Fact]
    public void SameTick_OverlappingPlaceBuilding_BothArrivalOrders_IdenticalEveryTick()
    {
        RulesDatabase rules = TestRules.Load();
        SimWorld worldA = CreateBuildRaceWorld(rules, seed: 501);
        SimWorld worldB = CreateBuildRaceWorld(rules, seed: 501);

        Assert.Equal(worldA.ComputeStateHash(), worldB.ComputeStateHash());

        var p1Place = new PlaceBuildingCommand(1, "pillbox", new Int2(20, 20));
        var p2Place = new PlaceBuildingCommand(2, "pillbox", new Int2(20, 20));

        // World A receives P1 first, then P2.
        worldA.EnqueueCommand(p1Place);
        worldA.EnqueueCommand(p2Place);

        // World B receives P2 first, then P1.
        worldB.EnqueueCommand(p2Place);
        worldB.EnqueueCommand(p1Place);

        for (int t = 0; t < 100; t++)
        {
            worldA.Step();
            worldB.Step();
            Assert.Equal(worldA.ComputeStateHash(), worldB.ComputeStateHash());
        }

        // Canonical order (PlayerId ascending) awards the contested tile to Player 1 in both worlds.
        var placedA = Assert.Single(worldA.Buildings, b => b.DefId == "pillbox");
        var placedB = Assert.Single(worldB.Buildings, b => b.DefId == "pillbox");
        Assert.Equal(1, placedA.OwnerId);
        Assert.Equal(1, placedB.OwnerId);
        Assert.Equal(new Int2(20, 20), placedA.OriginTile);
        Assert.Equal(new Int2(20, 20), placedB.OriginTile);
    }

    [Fact]
    public void SameTick_MultiTickMixedCommands_AllArrivalPermutations_IdenticalEveryTick()
    {
        RulesDatabase rules = TestRules.Load();
        SimWorld worldA = CreateCombatWorld(rules, seed: 777);
        SimWorld worldB = CreateCombatWorld(rules, seed: 777);
        SimWorld worldC = CreateCombatWorld(rules, seed: 777);

        int[] p1Units = worldA.Units.Where(u => u.OwnerId == 1).Select(u => u.Id).ToArray();
        int[] p2Units = worldA.Units.Where(u => u.OwnerId == 2).Select(u => u.Id).ToArray();
        int p1Power = worldA.Buildings.First(b => b.OwnerId == 1 && b.DefId == "power_plant").Id;
        int p2Power = worldA.Buildings.First(b => b.OwnerId == 2 && b.DefId == "power_plant").Id;

        for (int t = 0; t < 300; t++)
        {
            var p1Cmds = new List<ISimCommand>();
            var p2Cmds = new List<ISimCommand>();

            if (t == 0)
            {
                p1Cmds.Add(new QueueBuildCommand(1, "infantry"));
                p1Cmds.Add(new AttackMoveCommand(1, p1Units, new Int2(30, 20)));
                p2Cmds.Add(new QueueBuildCommand(2, "infantry"));
                p2Cmds.Add(new AttackMoveCommand(2, p2Units, new Int2(14, 20)));
            }
            else if (t == 60)
            {
                p1Cmds.Add(new StopCommand(1, p1Units));
                p1Cmds.Add(new MoveUnitsCommand(1, p1Units, new Int2(22, 20)));
                p2Cmds.Add(new StopCommand(2, p2Units));
                p2Cmds.Add(new MoveUnitsCommand(2, p2Units, new Int2(24, 20)));
            }
            else if (t == 120)
            {
                p1Cmds.Add(new RepairBuildingCommand(1, p1Power));
                p2Cmds.Add(new RepairBuildingCommand(2, p2Power));
            }
            else if (t == 180)
            {
                p1Cmds.Add(new SellBuildingCommand(1, p1Power));
                p2Cmds.Add(new SellBuildingCommand(2, p2Power));
            }

            // World A: P1 then P2
            foreach (var c in p1Cmds) worldA.EnqueueCommand(c);
            foreach (var c in p2Cmds) worldA.EnqueueCommand(c);

            // World B: P2 then P1
            foreach (var c in p2Cmds) worldB.EnqueueCommand(c);
            foreach (var c in p1Cmds) worldB.EnqueueCommand(c);

            // World C: interleaved P2, P1, P2, P1
            int maxLen = System.Math.Max(p1Cmds.Count, p2Cmds.Count);
            for (int i = 0; i < maxLen; i++)
            {
                if (i < p2Cmds.Count) worldC.EnqueueCommand(p2Cmds[i]);
                if (i < p1Cmds.Count) worldC.EnqueueCommand(p1Cmds[i]);
            }

            worldA.Step();
            worldB.Step();
            worldC.Step();

            ulong hashA = worldA.ComputeStateHash();
            Assert.Equal(hashA, worldB.ComputeStateHash());
            Assert.Equal(hashA, worldC.ComputeStateHash());
        }
    }

    [Fact]
    public void SameTick_SamePlayerCommands_PreservePerPlayerFifoOrder()
    {
        RulesDatabase rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 888, mapWidth: 32, mapHeight: 32, 1, 2);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(2, "conyard", new Int2(24, 24));

        // Interleave P2 command between P1's QueueBuild and CancelBuild in the same tick.
        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        world.EnqueueCommand(new QueueBuildCommand(2, "power_plant"));
        world.EnqueueCommand(new CancelBuildCommand(1, "power_plant"));

        world.Step();

        // P1 queued then cancelled -> P1 Buildings queue is empty; P2 queued -> P2 Buildings queue is active.
        Assert.Null(world.GetPlayer(1).GetQueue(ProductionTab.Buildings).Active);
        Assert.Equal("power_plant", world.GetPlayer(2).GetQueue(ProductionTab.Buildings).Active?.DefId);
    }

    [Theory]
    [InlineData("switchyard", "normal", 2026UL)]
    [InlineData("gridiron_basin", "brutal", 42UL)]
    [InlineData("proving_ground", "easy", 1337UL)]
    public void ComputerMatches_FixedSeeds_IdenticalRegardlessOfAiThinkOrder(string mapId, string difficulty, ulong seed)
    {
        RulesDatabase rules = TestRules.Load();
        string dataDir = MissionSystemTests.ResolveDataDirectory();
        MapDefinition map = MapDefinition.LoadFromFile(Path.Combine(dataDir, "maps", $"{mapId}.json"), rules);
        AiDatabase aiDb = AiDatabase.LoadFromFile(Path.Combine(dataDir, "ai.json"));
        AiProfile profile = aiDb.GetProfile(difficulty);

        // World 1: P1 AI thinks before P2 AI (standard order).
        var world1 = new SimWorld(rules, seed: seed, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
        map.ApplyTo(world1);
        var ai1A = new SkirmishAiController(1, rules, profile, seed + 100);
        var ai2A = new SkirmishAiController(2, rules, profile, seed + 200);

        // World 2: P2 AI thinks before P1 AI (reversed arrival order).
        var world2 = new SimWorld(rules, seed: seed, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
        map.ApplyTo(world2);
        var ai1B = new SkirmishAiController(1, rules, profile, seed + 100);
        var ai2B = new SkirmishAiController(2, rules, profile, seed + 200);

        for (int t = 0; t < 1000 && world1.Match.Phase == MatchPhase.InProgress; t++)
        {
            ai1A.Think(world1);
            ai2A.Think(world1);
            world1.Step();

            ai2B.Think(world2);
            ai1B.Think(world2);
            world2.Step();

            Assert.Equal(world1.ComputeStateHash(), world2.ComputeStateHash());
        }

        Assert.Equal(world1.Match.Phase, world2.Match.Phase);
        Assert.Equal(world1.Match.WinnerPlayerId, world2.Match.WinnerPlayerId);
    }

    /// <summary>
    /// The fixture was recorded with the last version that ran commands in arrival order (commit 2cd2485), where
    /// Player 2's order for the contested tile arrived first. It has its own copy of that version's rules, so changing
    /// unit costs does not touch it.
    /// </summary>
    [Fact]
    public void OlderReplay_StillPlaysInRecordedOrder()
    {
        string fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        RulesDatabase rules = RulesDatabase.LoadFromFile(Path.Combine(fixtures, "replay-v1-rules.json"));
        ReplayData replay = ReplayData.LoadFromFile(Path.Combine(fixtures, "replay-v1.json"));
        Assert.Equal(1, replay.FormatVersion);

        SimWorld world = CreateReplayWorld(rules);
        var recorder = ReplayRecorder.ForWorld(world, replay.Seed, replay.MapId, checkpointIntervalTicks: 20);
        var player = new ReplayPlayer(replay, rules);
        player.ValidateWorld(world);
        while (world.CurrentTick < replay.TotalTicks)
        {
            player.EnqueueCommandsForCurrentTick(world);
            recorder.CaptureAndStep(world);
        }

        Assert.Equal(replay.Checkpoints, recorder.Build(world).Checkpoints);
        Assert.Equal(2, Assert.Single(world.Buildings, b => b.DefId == "pillbox").OwnerId);

        // A copy recorded during playback keeps the old order too, and playing the replay by itself agrees.
        ReplayData copy = ReplayData.FromJson(recorder.Build(world).ToJson());
        Assert.Equal(1, copy.FormatVersion);
        Assert.True(new ReplayPlayer(copy, rules).PlayToEnd(CreateReplayWorld(rules)).IsMatch);
        Assert.True(new ReplayPlayer(replay, rules).PlayToEnd(CreateReplayWorld(rules)).IsMatch);
        Assert.False(DesyncFinder.Find(replay, rules, () => CreateReplayWorld(rules), () => CreateReplayWorld(rules)).IsDesynced);
    }

    [Fact]
    public void NewReplay_RecordsAndPlaysInPlayerOrder()
    {
        RulesDatabase rules = TestRules.Load();
        ReplayData replay = ReplayData.FromJson(RecordContest(rules).ToJson());
        Assert.Equal(ReplayData.CurrentFormatVersion, replay.FormatVersion);
        Assert.Equal([1, 2], replay.TickCommands[^1].Commands.Select(c => c.PlayerId));

        SimWorld world = CreateReplayWorld(rules);
        Assert.True(new ReplayPlayer(replay, rules).PlayToEnd(world).IsMatch);
        Assert.Equal(1, Assert.Single(world.Buildings, b => b.DefId == "pillbox").OwnerId);

        // A world that played an older replay before goes back to player order.
        SimWorld reused = CreateReplayWorld(rules);
        reused.CommandQueue.KeepsArrivalOrder = true;
        Assert.True(new ReplayPlayer(replay, rules).PlayToEnd(reused).IsMatch);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void UnknownReplayVersions_AreRejected(int version)
    {
        string json = RecordContest(TestRules.Load()).ToJson().Replace($"\"formatVersion\":{ReplayData.CurrentFormatVersion}", $"\"formatVersion\":{version}");
        Assert.Throws<ReplayValidationException>(() => ReplayData.FromJson(json));
    }

    private static SimWorld CreateReplayWorld(RulesDatabase rules)
    {
        var world = new SimWorld(rules, seed: 501, mapWidth: 48, mapHeight: 48, 1, 2);
        SpawnBuildRaceBases(world);
        return world;
    }

    /// <summary>Both players order a pillbox on the same tile in the same tick, and Player 2's order arrives first.</summary>
    private static ReplayData RecordContest(RulesDatabase rules)
    {
        SimWorld world = CreateReplayWorld(rules);
        var recorder = ReplayRecorder.ForWorld(world, 501, "contest", checkpointIntervalTicks: 20);
        int placeTick = rules.GetBuilding("pillbox").BuildTicks + 5;
        for (int t = 0; t < placeTick + 60; t++)
        {
            if (t == 0)
            {
                world.EnqueueCommand(new QueueBuildCommand(2, "pillbox"));
                world.EnqueueCommand(new QueueBuildCommand(1, "pillbox"));
            }
            else if (t == placeTick)
            {
                world.EnqueueCommand(new PlaceBuildingCommand(2, "pillbox", new Int2(20, 20)));
                world.EnqueueCommand(new PlaceBuildingCommand(1, "pillbox", new Int2(20, 20)));
            }
            recorder.CaptureAndStep(world);
        }
        return recorder.Build(world);
    }

    private static SimWorld CreateCombatWorld(RulesDatabase rules, ulong seed)
    {
        var world = new SimWorld(rules, seed: seed, mapWidth: 48, mapHeight: 48, 1, 2);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 18));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(5, 22));
        world.SpawnBuildingDirect(1, "barracks", new Int2(9, 18));
        world.SpawnUnitDirect(1, "light_tank", new Int2(14, 19));
        world.SpawnUnitDirect(1, "light_tank", new Int2(14, 21));

        world.SpawnBuildingDirect(2, "conyard", new Int2(38, 18));
        world.SpawnBuildingDirect(2, "power_plant", new Int2(38, 22));
        world.SpawnBuildingDirect(2, "barracks", new Int2(35, 18));
        world.SpawnUnitDirect(2, "light_tank", new Int2(30, 19));
        world.SpawnUnitDirect(2, "light_tank", new Int2(30, 21));

        return world;
    }
}
