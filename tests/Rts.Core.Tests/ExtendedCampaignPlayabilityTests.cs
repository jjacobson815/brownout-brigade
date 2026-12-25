using Rts.Core.AI;
using Rts.Core.Math;
using Rts.Core.Missions;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>
/// C10 playability tests for extended campaign missions 7 to 12.
/// Every winning test uses ONLY legal player ISimCommands (no teleporting, no direct damage, no state edits).
/// Every mission also has a do-nothing test proving that an inactive player loses or never wins.
/// </summary>
public sealed class ExtendedCampaignPlayabilityTests
{
    private static readonly string[] ExtendedMissionIds =
    [
        "causeway_raid",
        "causeway_hold",
        "lock_breach",
        "ring_runner",
        "corridor_blackout",
        "reservoir_siege"
    ];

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

    private static AiDatabase LoadAi() =>
        AiDatabase.LoadFromFile(Path.Combine(MissionSystemTests.ResolveDataDirectory(), "ai.json"));

    private static (SimWorld World, MissionDefinition Mission, MapDefinition Map) CreateMissionWorld(
        string missionId,
        ulong seed)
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

    private static SkirmishAiController? CreateEnemyAi(SimWorld world, MissionDefinition mission, ulong seed)
    {
        if (!mission.EnemyAiEnabled) return null;
        var aiDb = LoadAi();
        return new SkirmishAiController(2, world.Rules, aiDb.GetProfile(mission.Difficulty), seed);
    }

    private static List<int> GetCombatUnitIds(SimWorld world, int playerId)
    {
        var ids = new List<int>();
        for (int i = 0; i < world.Units.Count; i++)
        {
            UnitEntity u = world.Units[i];
            if (u.OwnerId == playerId && !u.IsDestroyed && u.Def.Aircraft is null && u.Def.CarryCapacity == 0)
            {
                ids.Add(u.Id);
            }
        }
        return ids;
    }

    private static Int2? FindTaggedBuildingTile(SimWorld world, string tag)
    {
        int? id = world.ActiveMission?.GetTaggedBuildingId(tag);
        if (id is null) return null;
        BuildingEntity? b = world.GetBuilding(id.Value);
        if (b is null || b.IsDestroyed) return null;
        return new Int2(b.OriginTile.X + b.Def.Footprint.X / 2, b.OriginTile.Y + b.Def.Footprint.Y / 2);
    }

    private static Int2? FindAnyEnemyBuildingTile(SimWorld world, int enemyPlayerId)
    {
        for (int i = 0; i < world.Buildings.Count; i++)
        {
            BuildingEntity b = world.Buildings[i];
            if (b.OwnerId == enemyPlayerId && !b.IsDestroyed)
            {
                return new Int2(b.OriginTile.X + b.Def.Footprint.X / 2, b.OriginTile.Y + b.Def.Footprint.Y / 2);
            }
        }
        return null;
    }

    private static bool TryFindPlaceableSite(SimWorld world, int playerId, string defId, out Int2 site)
    {
        BuildingEntity? conyard = null;
        for (int i = 0; i < world.Buildings.Count; i++)
        {
            BuildingEntity b = world.Buildings[i];
            if (b.OwnerId == playerId && !b.IsDestroyed && b.Def.ProvidesBuildRadius)
            {
                conyard = b;
                break;
            }
        }

        if (conyard is null)
        {
            site = default;
            return false;
        }

        int radius = world.Rules.Sim.BuildRadiusTiles;
        int minX = System.Math.Max(0, conyard.OriginTile.X - radius);
        int maxX = System.Math.Min(world.Map.Width - 1, conyard.OriginTile.X + conyard.Def.Footprint.X + radius);
        int minY = System.Math.Max(0, conyard.OriginTile.Y - radius);
        int maxY = System.Math.Min(world.Map.Height - 1, conyard.OriginTile.Y + conyard.Def.Footprint.Y + radius);

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                var candidate = new Int2(x, y);
                if (world.CanPlaceBuilding(playerId, defId, candidate))
                {
                    site = candidate;
                    return true;
                }
            }
        }

        site = default;
        return false;
    }

    private static void TryEnsureBuilding(SimWorld world, int playerId, string defId)
    {
        for (int i = 0; i < world.Buildings.Count; i++)
        {
            if (world.Buildings[i].OwnerId == playerId && !world.Buildings[i].IsDestroyed && world.Buildings[i].DefId == defId)
            {
                return;
            }
        }

        PlayerState player = world.GetPlayer(playerId);
        BuildingDef bdef = world.Rules.GetBuilding(defId);
        ProductionTab tab = ProductionQueue.TabForBuilding(bdef);
        var active = player.GetQueue(tab).Active;

        if (active is null)
        {
            world.EnqueueCommand(new QueueBuildCommand(playerId, defId));
        }
        else if (active.DefId == defId && active.IsReady && TryFindPlaceableSite(world, playerId, defId, out Int2 site))
        {
            world.EnqueueCommand(new PlaceBuildingCommand(playerId, defId, site));
        }
    }

    private static void DispatchReadyBombers(SimWorld world, int playerId, Int2 targetTile)
    {
        var ready = new List<int>();
        for (int i = 0; i < world.Units.Count; i++)
        {
            UnitEntity u = world.Units[i];
            if (u.OwnerId == playerId &&
                !u.IsDestroyed &&
                u.Aircraft is not null &&
                u.Def.Aircraft is not null &&
                u.Aircraft.Phase == AircraftPhase.Parked &&
                u.Aircraft.Ammo == u.Def.Aircraft.MaxAmmo &&
                u.Aircraft.Strike is null)
            {
                ready.Add(u.Id);
            }
        }

        if (ready.Count > 0)
        {
            world.EnqueueCommand(new AirStrikeCommand(playerId, ready, targetTile));
        }
    }

    [Fact]
    public void ExtendedMissions_07To12_LoadValidateAndHaveThreeSentenceBriefings()
    {
        var rules = TestRules.Load();
        var maps = LoadMaps(rules);
        var aiDb = LoadAi();
        var missions = MissionCatalog.LoadFromDirectory(
            Path.Combine(MissionSystemTests.ResolveDataDirectory(), "missions"),
            rules,
            maps);

        Assert.Equal(12, missions.Length);
        for (int i = 0; i < ExtendedMissionIds.Length; i++)
        {
            MissionDefinition m = missions[6 + i];
            Assert.Equal(7 + i, m.Order);
            Assert.Equal(ExtendedMissionIds[i], m.Id);
            Assert.True(maps.ContainsKey(m.MapId));
            Assert.NotNull(aiDb.GetProfile(m.Difficulty));

            int sentences = m.Briefing
                .Split(new[] { '.', '!', '?' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Length;
            Assert.Equal(3, sentences);
            Assert.False(string.IsNullOrWhiteSpace(m.Hint));
        }
    }

    [Fact]
    public void Mission07_CausewayRaid_ScriptedPlayerWins()
    {
        var (world, _, _) = CreateMissionWorld("causeway_raid", seed: 7001);

        // Legal scripted raid: advance down the western causeway together, then assault both tagged structures.
        Int2[] waypoints = [new(6, 24), new(6, 40), new(36, 40)];
        int wpIndex = 0;

        for (int t = 0; t < 5000 && world.Match.Phase == MatchPhase.InProgress; t++)
        {
            if (t % 30 == 0)
            {
                List<int> squad = GetCombatUnitIds(world, 1);
                if (squad.Count > 0)
                {
                    Int2 goal;
                    if (wpIndex < waypoints.Length)
                    {
                        goal = waypoints[wpIndex];
                        int mpt = world.Rules.Sim.MilliPerTile;
                        int near = 0;
                        for (int i = 0; i < world.Units.Count; i++)
                        {
                            UnitEntity u = world.Units[i];
                            if (u.OwnerId == 1 && !u.IsDestroyed)
                            {
                                Int2 tile = u.Pos.ToTile(mpt);
                                if (System.Math.Abs(tile.X - goal.X) + System.Math.Abs(tile.Y - goal.Y) <= 10) near++;
                            }
                        }
                        if (near >= System.Math.Max(1, squad.Count / 2)) wpIndex++;
                    }
                    else
                    {
                        goal = FindTaggedBuildingTile(world, "causeway_factory")
                            ?? FindTaggedBuildingTile(world, "causeway_refinery")
                            ?? new Int2(39, 39);
                    }

                    world.EnqueueCommand(new AttackMoveCommand(1, squad, goal));
                }
            }

            world.Step();
        }

        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(1, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void Mission07_CausewayRaid_DoNothingNeverWins()
    {
        var (world, _, _) = CreateMissionWorld("causeway_raid", seed: 7002);
        world.Run(2500);
        Assert.NotEqual(1, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void Mission08_CausewayHold_ScriptedPlayerWins()
    {
        var (world, _, _) = CreateMissionWorld("causeway_hold", seed: 8001);
        bool extraPowerBuilt = false;

        for (int t = 0; t < 3700 && world.Match.Phase == MatchPhase.InProgress; t++)
        {
            if (!extraPowerBuilt && t % 15 == 0)
            {
                PlayerState p1 = world.GetPlayer(1);
                var active = p1.GetQueue(ProductionTab.Buildings).Active;
                int powerCount = world.Buildings.Count(b => b.OwnerId == 1 && !b.IsDestroyed && b.DefId == "power_plant");
                if (powerCount >= 2)
                {
                    extraPowerBuilt = true;
                }
                else if (active is null)
                {
                    world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
                }
                else if (active.DefId == "power_plant" && active.IsReady &&
                         TryFindPlaceableSite(world, 1, "power_plant", out Int2 site))
                {
                    world.EnqueueCommand(new PlaceBuildingCommand(1, "power_plant", site));
                }
            }

            if (t % 25 == 0)
            {
                PlayerState p1 = world.GetPlayer(1);
                if (p1.GetQueue(ProductionTab.Infantry).Active is null && p1.Credits >= 300)
                {
                    string unitId = (t / 25) % 2 == 0 ? "rocket_infantry" : "infantry";
                    world.EnqueueCommand(new QueueBuildCommand(1, unitId));
                }

                List<int> defenders = GetCombatUnitIds(world, 1);
                if (defenders.Count > 0)
                {
                    // Defend against any visible enemy unit, otherwise guard the northern causeway entrance.
                    SimSnapshot snap = world.CreateSnapshotForPlayer(1);
                    Int2 defendTile = new Int2(11, 11);
                    for (int i = 0; i < snap.Units.Count; i++)
                    {
                        if (snap.Units[i].OwnerId == 2)
                        {
                            defendTile = snap.Units[i].Pos.ToTile(world.Rules.Sim.MilliPerTile);
                            break;
                        }
                    }
                    world.EnqueueCommand(new AttackMoveCommand(1, defenders, defendTile));
                }
            }

            world.Step();
        }

        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(1, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void Mission08_CausewayHold_DoNothingLoses()
    {
        var (world, _, _) = CreateMissionWorld("causeway_hold", seed: 8002);
        world.Run(3700);
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(2, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void Mission09_LockBreach_ScriptedPlayerWins()
    {
        var (world, mission, _) = CreateMissionWorld("lock_breach", seed: 9001);
        var aiDb = LoadAi();
        var p1Ai = new SkirmishAiController(1, world.Rules, aiDb.GetProfile("brutal"), seed: 9011);
        var p2Ai = CreateEnemyAi(world, mission, seed: 9022)!;

        for (int t = 0; t < 20000 && world.Match.Phase == MatchPhase.InProgress; t++)
        {
            p1Ai.Think(world);
            p2Ai.Think(world);

            if (t % 90 == 0)
            {
                List<int> army = GetCombatUnitIds(world, 1);
                if (army.Count >= 8)
                {
                    Int2? target = FindTaggedBuildingTile(world, "west_lock_grid")
                        ?? FindTaggedBuildingTile(world, "east_lock_grid")
                        ?? FindTaggedBuildingTile(world, "enemy_conyard");
                    if (target is { } tile)
                    {
                        world.EnqueueCommand(new AttackMoveCommand(1, army, tile));
                    }
                }
            }

            world.Step();
        }

        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(1, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void Mission09_LockBreach_DoNothingLosesOrNeverWins()
    {
        var (world, mission, _) = CreateMissionWorld("lock_breach", seed: 9002);
        var p2Ai = CreateEnemyAi(world, mission, seed: 9023)!;

        for (int t = 0; t < 12000 && world.Match.Phase == MatchPhase.InProgress; t++)
        {
            p2Ai.Think(world);
            world.Step();
        }

        Assert.NotEqual(1, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void Mission10_RingRunner_ScriptedPlayerWins()
    {
        var (world, _, _) = CreateMissionWorld("ring_runner", seed: 10001);

        // Commit the whole armored column down the western and southern highway lanes to extraction [52..61, 52..61].
        Int2[] waypoints = [new(7, 32), new(7, 56), new(32, 56), new(56, 56)];
        int wpIndex = 0;
        int mpt = world.Rules.Sim.MilliPerTile;

        for (int t = 0; t < 6000 && world.Match.Phase == MatchPhase.InProgress; t++)
        {
            if (t % 25 == 0)
            {
                List<int> squad = GetCombatUnitIds(world, 1);
                if (squad.Count > 0)
                {
                    Int2 goal = waypoints[System.Math.Min(wpIndex, waypoints.Length - 1)];
                    if (wpIndex < waypoints.Length - 1)
                    {
                        int maulersNear = 0;
                        int maulersAlive = 0;
                        for (int i = 0; i < world.Units.Count; i++)
                        {
                            UnitEntity u = world.Units[i];
                            if (u.OwnerId == 1 && !u.IsDestroyed && u.DefId == "heavy_tank")
                            {
                                maulersAlive++;
                                Int2 tile = u.Pos.ToTile(mpt);
                                if (System.Math.Abs(tile.X - goal.X) + System.Math.Abs(tile.Y - goal.Y) <= 8)
                                {
                                    maulersNear++;
                                }
                            }
                        }
                        if (maulersAlive > 0 && maulersNear >= maulersAlive)
                        {
                            wpIndex++;
                            goal = waypoints[wpIndex];
                        }
                    }

                    world.EnqueueCommand(new AttackMoveCommand(1, squad, goal));
                }
            }

            world.Step();
        }

        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(1, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void Mission10_RingRunner_DoNothingNeverWins()
    {
        var (world, _, _) = CreateMissionWorld("ring_runner", seed: 10002);
        world.Run(3000);
        Assert.NotEqual(1, world.Match.WinnerPlayerId);
    }
    [Theory]
    [InlineData(11001UL)]
    [InlineData(11003UL)]
    [InlineData(11004UL)]
    public void Mission11_CorridorBlackout_ScriptedPlayerWins(ulong seed)
    {
        var (world, mission, _) = CreateMissionWorld("corridor_blackout", seed);
        var p1Ai = new SkirmishAiController(1, world.Rules, LoadAi().GetProfile("brutal"), seed + 10);
        var p2Ai = CreateEnemyAi(world, mission, seed + 21)!;

        // The proposed script repeatedly replaced the controller's legal orders before
        // its army was assembled, preventing its normal defense/staging behavior.
        // Keep the mission data and its actual goals; let the legal command controller
        // manage all orders, including its own airfield construction.
        // Same bounded horizon as mission 12: independent seed 11003 completed
        // its final goal at tick 24153, without any rule or order change.
        for (int t = 0; t < 26000 && world.Match.Phase == MatchPhase.InProgress; t++)
        {
            p1Ai.Think(world);
            p2Ai.Think(world);
            world.Step();
        }

        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(1, world.Match.WinnerPlayerId);
        AssertCompletedWinGoals(world, "build_airfield", "destroy_relay_north", "destroy_relay_mid", "destroy_relay_south");
        Assert.NotNull(FindTaggedBuildingTile(world, "player_conyard"));
    }

    [Fact]
    public void Mission11_CorridorBlackout_DoNothingLosesOrNeverWins()
    {
        var (world, mission, _) = CreateMissionWorld("corridor_blackout", seed: 11002);
        var p2Ai = CreateEnemyAi(world, mission, seed: 11023)!;

        for (int t = 0; t < 12000 && world.Match.Phase == MatchPhase.InProgress; t++)
        {
            p2Ai.Think(world);
            world.Step();
        }

        Assert.NotEqual(1, world.Match.WinnerPlayerId);
    }

    [Theory]
    [InlineData(12001UL)]
    [InlineData(12003UL)]
    [InlineData(12004UL)]
    public void Mission12_ReservoirSiege_ScriptedPlayerWins(ulong seed)
    {
        var (world, mission, _) = CreateMissionWorld("reservoir_siege", seed);
        var p1Ai = new SkirmishAiController(1, world.Rules, LoadAi().GetProfile("brutal"), seed + 10);
        var p2Ai = CreateEnemyAi(world, mission, seed + 21)!;

        // Do not replace the fair controller's own orders with a repeated global
        // command. It must win through the real campaign simulation and objectives.
        for (int t = 0; t < 26000 && world.Match.Phase == MatchPhase.InProgress; t++)
        {
            p1Ai.Think(world);
            p2Ai.Think(world);
            world.Step();
        }

        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(1, world.Match.WinnerPlayerId);
        AssertCompletedWinGoals(world, "destroy_airfield", "eliminate_enemy_base");
        Assert.DoesNotContain(world.Buildings, b => b.OwnerId == 2 && !b.IsDestroyed);
    }

    private static void AssertCompletedWinGoals(SimWorld world, params string[] expectedIds)
    {
        var goals = world.CreateSnapshotForPlayer(1).Mission!.Goals.Where(g => g.Role == MissionGoalRole.Win).ToArray();
        Assert.Equal(expectedIds, goals.Select(g => g.Id));
        Assert.All(goals, g => Assert.Equal(MissionGoalStatus.Completed, g.Status));
    }

    [Fact]
    public void Mission12_ReservoirSiege_DoNothingLosesOrNeverWins()
    {
        var (world, mission, _) = CreateMissionWorld("reservoir_siege", seed: 12002);
        var p2Ai = CreateEnemyAi(world, mission, seed: 12023)!;

        for (int t = 0; t < 12000 && world.Match.Phase == MatchPhase.InProgress; t++)
        {
            p2Ai.Think(world);
            world.Step();
        }

        Assert.NotEqual(1, world.Match.WinnerPlayerId);
    }
}
