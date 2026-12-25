using Rts.Core.AI;
using Rts.Core.Math;
using Rts.Core.Missions;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>
/// NEON-16 Part 1 verification tests for the integer-only mission system:
/// catalog loading, all three missions (First Shift, Blackout Watch, Substation Strike),
/// fog-of-war safety on mission snapshots, tick-by-tick determinism with fixed seed and commands,
/// validation errors, and skirmish regression parity.
/// </summary>
public sealed class MissionSystemTests
{
    internal static string ResolveDataDirectory()
    {
        string outputCopy = Path.Combine(AppContext.BaseDirectory, "data");
        if (Directory.Exists(Path.Combine(outputCopy, "missions")))
        {
            return outputCopy;
        }

        // Fallback when Rts.Core.Tests.csproj is not modified to copy data/missions to bin output.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "data");
            if (Directory.Exists(Path.Combine(candidate, "missions")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate data/missions from test output or repository root.");
    }

    private static Dictionary<string, MapDefinition> LoadMaps(RulesDatabase rules)
    {
        string mapsDir = Path.Combine(ResolveDataDirectory(), "maps");
        var maps = new Dictionary<string, MapDefinition>(StringComparer.Ordinal);
        foreach (string file in Directory.GetFiles(mapsDir, "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            var map = MapDefinition.LoadFromFile(file, rules);
            maps[map.Id] = map;
        }
        return maps;
    }

    private static (SimWorld World, MissionDefinition Mission, MapDefinition Map) CreateMissionWorld(
        string missionId,
        ulong seed = 1001)
    {
        var rules = TestRules.Load();
        var maps = LoadMaps(rules);
        var missions = MissionCatalog.LoadFromDirectory(Path.Combine(ResolveDataDirectory(), "missions"), rules, maps);
        var mission = Assert.Single(missions, m => m.Id == missionId);
        var map = maps[mission.MapId];

        var world = new SimWorld(rules, seed: seed, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
        map.ApplyTo(world);
        world.AttachMission(mission);
        return (world, mission, map);
    }

    private static void BuildAndPlace(SimWorld world, int playerId, string defId, Int2 originTile)
    {
        world.EnqueueCommand(new QueueBuildCommand(playerId, defId));
        for (int i = 0; i < 400; i++)
        {
            world.Step();
            var player = world.GetPlayer(playerId);
            var tab = ProductionQueue.TabForBuilding(world.Rules.GetBuilding(defId));
            var active = player.GetQueue(tab).Active;
            if (active is not null && active.DefId == defId && active.IsReady)
            {
                world.EnqueueCommand(new PlaceBuildingCommand(playerId, defId, originTile));
                world.Step();
                return;
            }
        }
        throw new InvalidOperationException($"Building '{defId}' did not finish in 400 ticks.");
    }

    [Fact]
    public void MissionCatalog_LoadsAllTwelveMissions_AgainstExistingMaps()
    {
        var rules = TestRules.Load();
        var maps = LoadMaps(rules);
        var missions = MissionCatalog.LoadFromDirectory(Path.Combine(ResolveDataDirectory(), "missions"), rules, maps);

        Assert.Equal(12, missions.Length);
        Assert.Equal("first_shift", missions[0].Id);
        Assert.Equal("blackout_watch", missions[1].Id);
        Assert.Equal("substation_strike", missions[2].Id);
        Assert.Equal("convoy_run", missions[3].Id);
        Assert.Equal("grid_defense", missions[4].Id);
        Assert.Equal("final_surge", missions[5].Id);

        foreach (var mission in missions)
        {
            Assert.True(maps.ContainsKey(mission.MapId), $"Mission '{mission.Id}' references missing map '{mission.MapId}'.");
            var map = maps[mission.MapId];
            var world = new SimWorld(rules, seed: 42, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
            map.ApplyTo(world);
            world.AttachMission(mission);

            var snap = world.CreateSnapshotForPlayer(1);
            Assert.NotNull(snap.Mission);
            Assert.Equal(mission.Id, snap.Mission!.MissionId);
            Assert.Equal(mission.Goals.Count, snap.Mission.Goals.Count);
        }
    }

    [Fact]
    public void Mission1_FirstShift_NoEnemyAttackUntilBarracksBuilt_ThenCompletesOnGoals()
    {
        var (world, _, _) = CreateMissionWorld("first_shift", seed: 101);
        var hq = Assert.Single(world.Buildings, b => b.OwnerId == 1 && b.DefId == "conyard");
        int initialHqHp = hq.Hp;

        // Wait 600 ticks without building a Barracks: no enemy attack wave may spawn or attack Player 1.
        for (int i = 0; i < 600; i++)
        {
            world.Step();
            Assert.False(world.ActiveMission!.IsTriggerFired("enemy_probe_on_barracks"));
            Assert.DoesNotContain(world.Units, u => u.OwnerId == 2);
            Assert.Empty(world.LastTickAttacks);
        }
        Assert.Equal(initialHqHp, hq.Hp);

        // Build Power Plant, Ore Refinery (spawns Harvester), and Barracks.
        BuildAndPlace(world, 1, "power_plant", new Int2(2, 5));
        BuildAndPlace(world, 1, "refinery", new Int2(9, 5));
        Assert.Contains(world.Units, u => u.OwnerId == 1 && u.DefId == "harvester");
        Assert.False(world.ActiveMission!.IsTriggerFired("enemy_probe_on_barracks"));

        BuildAndPlace(world, 1, "barracks", new Int2(5, 9));

        // Enemy probe trigger must fire once Barracks is built.
        Assert.True(world.ActiveMission.IsTriggerFired("enemy_probe_on_barracks"));
        Assert.Equal(3, world.Units.Count(u => u.OwnerId == 2));

        // Train 3 Rifle Infantry to complete all Mission 1 win goals.
        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));

        for (int i = 0; i < 400 && world.Match.Phase != MatchPhase.Ended; i++)
        {
            world.Step();
        }

        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(1, world.Match.WinnerPlayerId);

        var snap = world.CreateSnapshotForPlayer(1);
        Assert.NotNull(snap.Mission);
        Assert.All(snap.Mission!.Goals, g => Assert.Equal(MissionGoalStatus.Completed, g.Status));
    }

    [Fact]
    public void Mission2_BlackoutWatch_SpawnsGrowingWaves_AndWinsAtTargetTick()
    {
        var (world, _, _) = CreateMissionWorld("blackout_watch", seed: 202);

        // Reinforce Player 1's choke point so the holdout test survives all 4 waves cleanly.
        world.SpawnBuildingDirect(1, "pillbox", new Int2(14, 12));
        world.SpawnBuildingDirect(1, "gun_turret", new Int2(13, 14));
        world.SpawnUnitDirect(1, "heavy_tank", new Int2(11, 13));
        world.SpawnUnitDirect(1, "heavy_tank", new Int2(12, 13));
        world.SpawnUnitDirect(1, "heavy_tank", new Int2(13, 13));

        world.Run(599);
        Assert.False(world.ActiveMission!.IsTriggerFired("wave_1"));
        Assert.Equal(0, world.Units.Count(u => u.OwnerId == 2));

        world.Step(); // tick 600
        Assert.True(world.ActiveMission.IsTriggerFired("wave_1"));
        int wave1Count = world.Units.Count(u => u.OwnerId == 2);
        Assert.Equal(3, wave1Count);

        world.Run(800); // tick 1400
        Assert.True(world.ActiveMission.IsTriggerFired("wave_2"));

        world.Run(800); // tick 2200
        Assert.True(world.ActiveMission.IsTriggerFired("wave_3"));

        world.Run(800); // tick 3000
        Assert.True(world.ActiveMission.IsTriggerFired("wave_4"));
        Assert.Equal(MatchPhase.InProgress, world.Match.Phase);

        world.Run(600); // tick 3600
        Assert.Equal(3600, world.CurrentTick);
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(1, world.Match.WinnerPlayerId);
        Assert.Equal(3600, world.Match.EndedAtTick);
    }

    [Fact]
    public void Mission2_BlackoutWatch_FailsImmediatelyWhenPlayerHqDestroyed()
    {
        var (world, _, _) = CreateMissionWorld("blackout_watch", seed: 203);
        int? hqId = world.ActiveMission!.GetTaggedBuildingId("player_hq");
        Assert.NotNull(hqId);
        var hq = world.GetBuilding(hqId.Value);
        Assert.NotNull(hq);

        hq.Damage(hq.MaxHp + 100);
        world.Step();

        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(2, world.Match.WinnerPlayerId);
        var snap = world.CreateSnapshotForPlayer(1);
        var failGoal = Assert.Single(snap.Mission!.Goals, g => g.Id == "protect_hq");
        Assert.Equal(MissionGoalStatus.Failed, failGoal.Status);
    }

    [Fact]
    public void Mission3_SubstationStrike_HasNoBase_HidesEnemyInfo_WinsOnTargetDestroyed_LosesWhenWiped()
    {
        // Win path + Fog-of-War verification
        var (winWorld, _, _) = CreateMissionWorld("substation_strike", seed: 303);

        Assert.DoesNotContain(winWorld.Buildings, b => b.OwnerId == 1);
        Assert.Equal(0, winWorld.GetPlayer(1).Credits);
        Assert.Equal(14, winWorld.Units.Count(u => u.OwnerId == 1));

        int? relayId = winWorld.ActiveMission!.GetTaggedBuildingId("relay_core");
        Assert.NotNull(relayId);
        var snap0 = winWorld.CreateSnapshotForPlayer(1);

        // Fog-of-war invariant: hidden enemy target building must not appear in player snapshot
        // and mission goal snapshot must not leak numeric enemy counts or coordinates.
        Assert.DoesNotContain(snap0.Buildings, b => b.Id == relayId.Value);
        var destroyGoal0 = Assert.Single(snap0.Mission!.Goals, g => g.Id == "destroy_relay");
        Assert.Null(destroyGoal0.CurrentValue);
        Assert.Null(destroyGoal0.TargetValue);
        Assert.DoesNotContain("36", destroyGoal0.Description);
        Assert.DoesNotContain("40", destroyGoal0.Description);

        // Destroying the named enemy building wins the mission.
        var relay = winWorld.GetBuilding(relayId.Value);
        Assert.NotNull(relay);
        relay.Damage(relay.MaxHp + 100);
        winWorld.Step();

        Assert.Equal(MatchPhase.Ended, winWorld.Match.Phase);
        Assert.Equal(1, winWorld.Match.WinnerPlayerId);
        var winSnap = winWorld.CreateSnapshotForPlayer(1);
        Assert.Equal(MissionGoalStatus.Completed, Assert.Single(winSnap.Mission!.Goals, g => g.Id == "destroy_relay").Status);

        // Loss path: losing the entire limited strike force fails the mission.
        var (loseWorld, _, _) = CreateMissionWorld("substation_strike", seed: 304);
        foreach (var unit in loseWorld.Units.Where(u => u.OwnerId == 1))
        {
            unit.Damage(unit.MaxHp + 100);
        }
        loseWorld.Step();

        Assert.Equal(MatchPhase.Ended, loseWorld.Match.Phase);
        Assert.Equal(2, loseWorld.Match.WinnerPlayerId);
        var loseSnap = loseWorld.CreateSnapshotForPlayer(1);
        Assert.Equal(MissionGoalStatus.Failed, Assert.Single(loseSnap.Mission!.Goals, g => g.Id == "keep_force_alive").Status);
    }

    [Theory]
    [InlineData("first_shift")]
    [InlineData("blackout_watch")]
    [InlineData("substation_strike")]
    public void Mission_SameSeedAndCommands_ProducesIdenticalStateHashOnEveryTick(string missionId)
    {
        const ulong seed = 90909UL;
        var (worldA, _, _) = CreateMissionWorld(missionId, seed);
        var (worldB, _, _) = CreateMissionWorld(missionId, seed);

        Assert.Equal(worldA.ComputeStateHash(), worldB.ComputeStateHash());

        for (int tick = 0; tick < 800; tick++)
        {
            if (tick == 10 && missionId == "first_shift")
            {
                worldA.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
                worldB.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
            }
            else if (tick == 10 && missionId == "substation_strike")
            {
                int[] idsA = worldA.Units.Where(u => u.OwnerId == 1).Select(u => u.Id).ToArray();
                int[] idsB = worldB.Units.Where(u => u.OwnerId == 1).Select(u => u.Id).ToArray();
                worldA.EnqueueCommand(new AttackMoveCommand(1, idsA, new Int2(24, 24)));
                worldB.EnqueueCommand(new AttackMoveCommand(1, idsB, new Int2(24, 24)));
            }
            else if (tick == 10 && missionId == "blackout_watch")
            {
                worldA.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
                worldB.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
            }

            worldA.Step();
            worldB.Step();

            Assert.Equal(worldA.ComputeStateHash(), worldB.ComputeStateHash());
        }
    }

    [Fact]
    public void SkirmishMatch_BehavesExactlyAsBefore_WhenNoMissionAttached()
    {
        var rules = TestRules.Load();
        var maps = LoadMaps(rules);
        var map = maps["switchyard"];
        var aiDb = SkirmishAiBaseTests.LoadAiDb();
        var profile = aiDb.GetProfile("normal");

        SimWorld RunSkirmish(ulong seed, out List<ulong> hashes)
        {
            var world = new SimWorld(rules, seed: seed, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
            map.ApplyTo(world);
            Assert.Null(world.ActiveMission);
            Assert.Null(world.CreateSnapshotForPlayer(1).Mission);

            var ai = new SkirmishAiController(2, rules, profile, seed: unchecked(seed + 1));
            hashes = new List<ulong>(300);
            for (int t = 0; t < 300; t++)
            {
                ai.Think(world);
                world.Step();
                hashes.Add(world.ComputeStateHash());
            }
            return world;
        }

        var w1 = RunSkirmish(2026UL, out var h1);
        var w2 = RunSkirmish(2026UL, out var h2);

        Assert.Equal(h1, h2);
        Assert.Equal(MatchPhase.InProgress, w1.Match.Phase);

        // Standard skirmish defeat still triggers when Player 2 loses all buildings.
        foreach (var b in w1.Buildings.Where(b => b.OwnerId == 2))
        {
            b.Damage(b.MaxHp + 100);
        }
        w1.Step();
        Assert.Equal(MatchPhase.Ended, w1.Match.Phase);
        Assert.Equal(1, w1.Match.WinnerPlayerId);
    }

    [Fact]
    public void MissionDefinition_RejectsInvalidConditionAndUnknownBuildingTag()
    {
        var rules = TestRules.Load();
        string badTagJson = """
        {
          "id": "bad_tag",
          "order": 1,
          "name": "Bad Tag",
          "summary": "Invalid tag reference",
          "mapId": "switchyard",
          "goals": [
            {
              "id": "g1",
              "description": "Destroy missing tag",
              "role": "win",
              "condition": { "type": "building_destroyed", "buildingTag": "does_not_exist" }
            }
          ]
        }
        """;

        Assert.Throws<MissionValidationException>(() => MissionDefinition.LoadFromJson(badTagJson, rules));
    }

    public static TheoryData<string> MissionsNamingPlayer99 => new()
    {
        """ "clearStartsForPlayers":[99], """,
        """ "startingCredits":{"99":500}, """,
        """ "initialPlacements":[{"kind":"unit","playerId":99,"defId":"infantry","tile":[20,20]}], """,
        """ "tagExistingBuildings":[{"playerId":99,"defId":"conyard","tag":"hq"}], """,
        """ "triggers":[{"id":"bad","condition":{"type":"time_reached","atTick":2},"actions":[{"type":"grant_credits","playerId":99,"amount":100}]}], """,
        """ "triggers":[{"id":"bad","condition":{"type":"time_reached","atTick":2},"actions":[{"type":"spawn_wave","playerId":99,"spawnTile":[20,20],"units":[{"defId":"infantry","count":1}]}]}], """,
        """ "triggers":[{"id":"bad","condition":{"type":"building_built","playerId":99,"defId":"conyard"},"actions":[{"type":"grant_credits","playerId":1,"amount":100}]}], """,
        """ "triggers":[{"id":"bad","condition":{"type":"units_left","playerId":99,"maxCount":0},"actions":[{"type":"grant_credits","playerId":1,"amount":100}]}], """,
        """ "triggers":[{"id":"bad","condition":{"type":"units_in_area","playerId":99,"count":1,"areaMin":[5,5],"areaMax":[10,10]},"actions":[{"type":"grant_credits","playerId":1,"amount":100}]}], """,
        """ "triggers":[{"id":"bad","condition":{"type":"low_power","playerId":99},"actions":[{"type":"grant_credits","playerId":1,"amount":100}]}], """,
        """ "triggers":[{"id":"bad","condition":{"type":"buildings_left","playerId":99,"maxCount":0},"actions":[{"type":"grant_credits","playerId":1,"amount":100}]}], """,
    };

    [Theory]
    [MemberData(nameof(MissionsNamingPlayer99))]
    public void MissionNamingAPlayerWithoutAStart_IsRefusedBeforeAnythingChanges(string part)
    {
        var rules = TestRules.Load();
        var map = LoadMaps(rules)["switchyard"];
        string json = "{\"id\":\"probe\",\"order\":1,\"name\":\"Probe\",\"summary\":\"Probe\",\"mapId\":\"switchyard\"," + part +
            "\"goals\":[{\"id\":\"g\",\"description\":\"Wait\",\"role\":\"win\",\"condition\":{\"type\":\"time_reached\",\"atTick\":40}}]}";

        var refused = Assert.Throws<MissionValidationException>(() => MissionDefinition.LoadFromJson(json, rules, map));
        Assert.Contains("player 99", refused.Message);

        // Without the map the file loads, so the world has to refuse it.
        var mission = MissionDefinition.LoadFromJson(json, rules);
        var world = new SimWorld(rules, seed: 1, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
        map.ApplyTo(world);
        ulong before = world.ComputeStateHash();
        Assert.Throws<ArgumentException>(() => world.AttachMission(mission));
        Assert.Null(world.ActiveMission);
        Assert.Equal(before, world.ComputeStateHash());
    }

    [Theory]
    [InlineData("""{"type":"units_in_area","playerId":99,"count":1,"areaMin":[5,5],"areaMax":[10,10]}""")]
    [InlineData("""{"type":"low_power","playerId":99}""")]
    [InlineData("""{"type":"buildings_left","playerId":99,"maxCount":0}""")]
    [InlineData("""{"type":"units_left","playerId":99,"maxCount":0}""")]
    public void GoalNamingAPlayerWithoutAStart_IsRefusedBeforeAnythingChanges(string condition)
    {
        var rules = TestRules.Load();
        var map = LoadMaps(rules)["switchyard"];
        string json = "{\"id\":\"probe\",\"order\":1,\"name\":\"Probe\",\"summary\":\"Probe\",\"mapId\":\"switchyard\"," +
            "\"goals\":[{\"id\":\"g\",\"description\":\"Probe\",\"role\":\"win\",\"condition\":" + condition + "}]}";

        var refused = Assert.Throws<MissionValidationException>(() => MissionDefinition.LoadFromJson(json, rules, map));
        Assert.Contains("player 99", refused.Message);

        var mission = MissionDefinition.LoadFromJson(json, rules);
        var world = new SimWorld(rules, seed: 1, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
        map.ApplyTo(world);
        ulong before = world.ComputeStateHash();
        Assert.Throws<ArgumentException>(() => world.AttachMission(mission));
        Assert.Null(world.ActiveMission);
        Assert.Equal(before, world.ComputeStateHash());
    }
}
