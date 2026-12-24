using Rts.Core.AI;
using Rts.Core.Math;
using Rts.Core.Missions;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>
/// C1 (NEON-19) tests for the 6-mission campaign:
/// Missions 4-6 (Convoy Run, Grid Defense, Final Surge), new integer-only condition kinds
/// (units_in_area, low_power, buildings_left), briefings/hints, viewer-safe snapshots,
/// tick-by-tick determinism, validation errors, and skirmish regression parity.
/// </summary>
public sealed class CampaignMissionsTests
{
    private static Dictionary<string, MapDefinition> LoadMaps(RulesDatabase rules)
    {
        string mapsDir = Path.Combine(MissionSystemTests.ResolveDataDirectory(), "maps");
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
        ulong seed = 2001)
    {
        var rules = TestRules.Load();
        var maps = LoadMaps(rules);
        var missions = MissionCatalog.LoadFromDirectory(
            Path.Combine(MissionSystemTests.ResolveDataDirectory(), "missions"),
            rules,
            maps);
        var mission = Assert.Single(missions, m => m.Id == missionId);
        var map = maps[mission.MapId];

        var world = new SimWorld(rules, seed: seed, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
        map.ApplyTo(world);
        world.AttachMission(mission);
        return (world, mission, map);
    }

    [Fact]
    public void AllSixMissions_HaveThreeSentenceBriefingsAndHints()
    {
        var rules = TestRules.Load();
        var maps = LoadMaps(rules);
        var missions = MissionCatalog.LoadFromDirectory(
            Path.Combine(MissionSystemTests.ResolveDataDirectory(), "missions"),
            rules,
            maps);

        Assert.Equal(10, missions.Length);
        for (int i = 0; i < missions.Length; i++)
        {
            Assert.Equal(i + 1, missions[i].Order);
            Assert.False(string.IsNullOrWhiteSpace(missions[i].Briefing));
            Assert.False(string.IsNullOrWhiteSpace(missions[i].Hint));
            int sentences = missions[i].Briefing
                .Split(new[] { '.', '!', '?' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Length;
            Assert.Equal(3, sentences);
        }
    }

    [Fact]
    public void Mission4_ConvoyRun_WinsWhenTwoHarvestersReachNorthernRefineryZone()
    {
        var (world, _, _) = CreateMissionWorld("convoy_run", seed: 401);
        var harvesters = world.Units.Where(u => u.OwnerId == 1 && u.DefId == "harvester").ToList();
        Assert.Equal(3, harvesters.Count);

        world.Step();
        Assert.Equal(MatchPhase.InProgress, world.Match.Phase);
        var snap0 = world.CreateSnapshotForPlayer(1);
        var escortGoal0 = Assert.Single(snap0.Mission!.Goals, g => g.Id == "escort_harvesters");
        Assert.Equal(0, escortGoal0.CurrentValue);
        Assert.Equal(2, escortGoal0.TargetValue);

        // Place two harvesters inside the northern depot area [4..14, 4..14].
        int mpt = world.Rules.Sim.MilliPerTile;
        harvesters[0].Pos = MilliPos.FromTileCenter(new Int2(8, 10), mpt);
        harvesters[1].Pos = MilliPos.FromTileCenter(new Int2(10, 10), mpt);

        world.Step();
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(1, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void Mission4_ConvoyRun_FailsWhenFewerThanTwoHarvestersRemain()
    {
        var (world, _, _) = CreateMissionWorld("convoy_run", seed: 402);
        var harvesters = world.Units.Where(u => u.OwnerId == 1 && u.DefId == "harvester").ToList();
        Assert.Equal(3, harvesters.Count);

        harvesters[0].Damage(harvesters[0].MaxHp + 100);
        harvesters[1].Damage(harvesters[1].MaxHp + 100);

        world.Step();
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(2, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void Mission4_ConvoyRun_FailsWhenDepotRefineryDestroyed()
    {
        var (world, _, _) = CreateMissionWorld("convoy_run", seed: 403);
        int depotId = world.ActiveMission!.GetTaggedBuildingId("depot_refinery")!.Value;
        var depot = world.GetBuilding(depotId)!;
        depot.Damage(depot.MaxHp + 100);

        world.Step();
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(2, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void Mission5_GridDefense_FailsImmediatelyOnLowPower()
    {
        var (world, _, _) = CreateMissionWorld("grid_defense", seed: 501);
        world.Step();
        Assert.Equal(MatchPhase.InProgress, world.Match.Phase);
        Assert.False(world.GetPlayer(1).IsLowPower);

        // Destroy 2 of the 3 Power Plants (300 -> 100 produced vs 160 consumed = Low Power).
        var plants = world.Buildings.Where(b => b.OwnerId == 1 && b.DefId == "power_plant").ToList();
        Assert.Equal(3, plants.Count);
        plants[0].Damage(plants[0].MaxHp + 100);
        plants[1].Damage(plants[1].MaxHp + 100);

        world.Step();
        Assert.True(world.GetPlayer(1).IsLowPower);
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(2, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void Mission6_FinalSurge_RequiresBothEnemyEliminationAndAirfield_AndHidesEnemyBuildingCount()
    {
        var (world, mission, _) = CreateMissionWorld("final_surge", seed: 601);
        Assert.True(mission.EnemyAiEnabled);
        Assert.False(mission.UseStandardMatchEnd);

        world.Step();
        var snap = world.CreateSnapshotForPlayer(1);
        var defeatGoal = Assert.Single(snap.Mission!.Goals, g => g.Id == "defeat_enemy");
        Assert.Null(defeatGoal.CurrentValue);
        Assert.Null(defeatGoal.TargetValue);

        // Destroy all enemy buildings without building an Airfield yet -> match must NOT end.
        foreach (var b in world.Buildings.Where(b => b.OwnerId == 2).ToList())
        {
            b.Damage(b.MaxHp + 100);
        }
        world.Step();
        Assert.Equal(MatchPhase.InProgress, world.Match.Phase);

        // Now add Player 1's Airfield -> both win goals complete -> Player 1 wins.
        world.SpawnBuildingDirect(1, "airfield", new Int2(12, 12));
        world.Step();
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(1, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void Mission6_FinalSurge_FailsWhenPlayerLosesAllBuildings()
    {
        var (world, _, _) = CreateMissionWorld("final_surge", seed: 602);
        foreach (var b in world.Buildings.Where(b => b.OwnerId == 1).ToList())
        {
            b.Damage(b.MaxHp + 100);
        }

        world.Step();
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(2, world.Match.WinnerPlayerId);
    }

    [Theory]
    [InlineData("convoy_run")]
    [InlineData("grid_defense")]
    [InlineData("final_surge")]
    public void Missions4To6_SameSeedAndCommands_ProduceIdenticalHashEveryTick(string missionId)
    {
        var rules = TestRules.Load();
        var aiDb = AiDatabase.LoadFromFile(Path.Combine(MissionSystemTests.ResolveDataDirectory(), "ai.json"));
        var (w1, m1, _) = CreateMissionWorld(missionId, seed: 7777);
        var (w2, m2, _) = CreateMissionWorld(missionId, seed: 7777);

        var ai1 = m1.EnemyAiEnabled ? new SkirmishAiController(2, rules, aiDb.GetProfile(m1.Difficulty), seed: 7778) : null;
        var ai2 = m2.EnemyAiEnabled ? new SkirmishAiController(2, rules, aiDb.GetProfile(m2.Difficulty), seed: 7778) : null;

        Assert.Equal(w1.ComputeStateHash(), w2.ComputeStateHash());
        for (int tick = 0; tick < 250; tick++)
        {
            ai1?.Think(w1);
            ai2?.Think(w2);
            w1.Step();
            w2.Step();
            Assert.Equal(w1.ComputeStateHash(), w2.ComputeStateHash());
        }
    }

    [Fact]
    public void MissionValidation_RejectsInvalidNewConditions()
    {
        var rules = TestRules.Load();

        const string badArea = """
        {
          "id": "bad_area", "order": 99, "name": "Bad", "summary": "Bad", "mapId": "spillway",
          "goals": [{ "id": "g1", "description": "x", "role": "win",
            "condition": { "type": "units_in_area", "playerId": 1, "count": 1, "areaMin": [10, 10], "areaMax": [5, 5] } }]
        }
        """;
        Assert.Throws<MissionValidationException>(() => MissionDefinition.LoadFromJson(badArea, rules));

        const string badLowPower = """
        {
          "id": "bad_lp", "order": 99, "name": "Bad", "summary": "Bad", "mapId": "switchyard",
          "goals": [{ "id": "g1", "description": "x", "role": "win",
            "condition": { "type": "low_power", "playerId": 1, "minDurationTicks": 0 } }]
        }
        """;
        Assert.Throws<MissionValidationException>(() => MissionDefinition.LoadFromJson(badLowPower, rules));

        const string badBuildingsLeft = """
        {
          "id": "bad_bl", "order": 99, "name": "Bad", "summary": "Bad", "mapId": "switchyard",
          "goals": [{ "id": "g1", "description": "x", "role": "win",
            "condition": { "type": "buildings_left", "playerId": 1 } }]
        }
        """;
        Assert.Throws<MissionValidationException>(() => MissionDefinition.LoadFromJson(badBuildingsLeft, rules));
    }

    [Fact]
    public void SkirmishMatches_WithoutMission_StayDeterministicAndHaveNullMissionSnapshot()
    {
        var rules = TestRules.Load();
        var maps = LoadMaps(rules);
        var aiDb = AiDatabase.LoadFromFile(Path.Combine(MissionSystemTests.ResolveDataDirectory(), "ai.json"));
        var map = maps["switchyard"];

        var w1 = new SimWorld(rules, seed: 2026, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
        var w2 = new SimWorld(rules, seed: 2026, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
        map.ApplyTo(w1);
        map.ApplyTo(w2);

        var ai1 = new SkirmishAiController(2, rules, aiDb.GetProfile("normal"), seed: 2027);
        var ai2 = new SkirmishAiController(2, rules, aiDb.GetProfile("normal"), seed: 2027);

        Assert.Null(w1.CreateSnapshotForPlayer(1).Mission);
        for (int i = 0; i < 300; i++)
        {
            ai1.Think(w1);
            ai2.Think(w2);
            w1.Step();
            w2.Step();
            Assert.Equal(w1.ComputeStateHash(), w2.ComputeStateHash());
        }
        Assert.Null(w1.CreateSnapshotForPlayer(1).Mission);
    }
}
