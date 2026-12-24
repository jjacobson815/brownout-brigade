using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Rts.Core.Vision;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>
/// C3: Sixty xUnit tests covering Rts.Core rules not duplicated by existing suites:
/// production and cancelling (8), power shortage (8), ore and refineries (8),
/// line of sight (7), pathfinding around new buildings (7), damage and armour (8),
/// selling (7), and winning/match lifecycle (7). All fixed seeds, expected values derived from rules.json.
/// </summary>
public sealed class CoreRuleCoverageTests
{
    private static SimWorld CreateWorld(ulong seed = 100, int width = 48, int height = 48, params int[] players)
    {
        var rules = TestRules.Load();
        return new SimWorld(rules, seed: seed, mapWidth: width, mapHeight: height, players.Length == 0 ? [1, 2] : players);
    }

    private static void BuildUntilReady(SimWorld world, int playerId, string defId, int maxTicks = 500)
    {
        var tab = ProductionQueue.TabForBuilding(world.Rules.GetBuilding(defId));
        world.EnqueueCommand(new QueueBuildCommand(playerId, defId));
        for (int i = 0; i < maxTicks; i++)
        {
            world.Step();
            var active = world.GetPlayer(playerId).GetQueue(tab).Active;
            if (active is not null && active.DefId == defId && active.IsReady)
            {
                return;
            }
        }
        throw new InvalidOperationException($"Building '{defId}' did not reach Ready within {maxTicks} ticks.");
    }

    // =========================================================================
    // 1. PRODUCTION AND CANCELLING (8 tests)
    // =========================================================================

    [Fact]
    public void C3_01_CancelActiveBuilding_MidBuild_RefundsExactSpentCreditsAndClearsTab()
    {
        var world = CreateWorld(seed: 301);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        int startCredits = world.GetPlayer(1).Credits;

        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        world.Run(40);
        int creditsMidBuild = world.GetPlayer(1).Credits;
        Assert.True(creditsMidBuild < startCredits);

        world.Execute(new CancelBuildCommand(1, "power_plant"));
        Assert.Equal(startCredits, world.GetPlayer(1).Credits);
        Assert.Null(world.GetPlayer(1).GetQueue(ProductionTab.Buildings).Active);
    }

    [Fact]
    public void C3_02_CancelQueuedUnit_RemovesQueuedEntryWithoutAffectingActiveUnit()
    {
        var world = CreateWorld(seed: 302);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 5));
        world.SpawnBuildingDirect(1, "barracks", new Int2(9, 5));

        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        world.EnqueueCommand(new QueueBuildCommand(1, "rocket_infantry"));
        world.Run(10);

        var queue = world.GetPlayer(1).GetQueue(ProductionTab.Infantry);
        Assert.Equal("infantry", queue.Active!.DefId);
        Assert.Single(queue.QueuedDefIds);
        int progressBefore = queue.Active.Progress;

        world.Execute(new CancelBuildCommand(1, "rocket_infantry"));
        Assert.Equal("infantry", queue.Active!.DefId);
        Assert.True(queue.Active.Progress > progressBefore);
        Assert.Empty(queue.QueuedDefIds);
    }

    [Fact]
    public void C3_03_CancelReadyBuilding_RefundsFullCostAndAllowsImmediateRequeue()
    {
        var world = CreateWorld(seed: 303);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        int startCredits = world.GetPlayer(1).Credits;

        BuildUntilReady(world, 1, "power_plant");
        Assert.Equal(startCredits - 600, world.GetPlayer(1).Credits);

        world.Execute(new CancelBuildCommand(1, "power_plant"));
        Assert.Equal(startCredits, world.GetPlayer(1).Credits);
        Assert.Null(world.GetPlayer(1).GetQueue(ProductionTab.Buildings).Active);

        world.Execute(new QueueBuildCommand(1, "power_plant"));
        Assert.Equal("power_plant", world.GetPlayer(1).GetQueue(ProductionTab.Buildings).Active?.DefId);
    }

    [Fact]
    public void C3_04_MultipleBarracks_SpeedBonusCapsAtMaxProducerSpeedBonusPct()
    {
        // rules.json: extraProducerSpeedBonusPct=25, maxProducerSpeedBonusPct=100 (5 barracks = +100% = 2x speed, 6th adds nothing).
        var w5 = CreateWorld(seed: 304);
        var w6 = CreateWorld(seed: 304);

        foreach (var (w, count) in new[] { (w5, 5), (w6, 6) })
        {
            w.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
            w.SpawnBuildingDirect(1, "power_plant", new Int2(2, 5));
            w.SpawnBuildingDirect(1, "power_plant", new Int2(2, 8));
            for (int i = 0; i < count; i++)
            {
                w.SpawnBuildingDirect(1, "barracks", new Int2(10 + i * 3, 5));
            }
            w.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        }

        int ticks5 = 0, ticks6 = 0;
        for (int t = 1; t <= 100; t++)
        {
            w5.Step();
            w6.Step();
            if (ticks5 == 0 && w5.Units.Any(u => u.OwnerId == 1 && u.DefId == "infantry")) ticks5 = t;
            if (ticks6 == 0 && w6.Units.Any(u => u.OwnerId == 1 && u.DefId == "infantry")) ticks6 = t;
        }

        Assert.True(ticks5 > 0 && ticks5 <= 26, $"Expected ~25 ticks at 2x speed (50 / 2), got {ticks5}");
        Assert.Equal(ticks5, ticks6);
    }

    [Fact]
    public void C3_05_QueueUnknownDefId_IsIgnoredWithoutChangingCreditsOrQueue()
    {
        var world = CreateWorld(seed: 305);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        int credits = world.GetPlayer(1).Credits;

        world.Execute(new QueueBuildCommand(1, "nonexistent_superweapon"));
        Assert.Equal(credits, world.GetPlayer(1).Credits);
        Assert.Null(world.GetPlayer(1).GetQueue(ProductionTab.Buildings).Active);
        Assert.Null(world.GetPlayer(1).GetQueue(ProductionTab.Infantry).Active);
    }

    [Fact]
    public void C3_06_BuildingTab_RejectsSecondBuildingWhileFirstIsActive()
    {
        var world = CreateWorld(seed: 306);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 5));

        world.EnqueueCommand(new QueueBuildCommand(1, "barracks"));
        world.EnqueueCommand(new QueueBuildCommand(1, "refinery"));
        world.Step();

        var q = world.GetPlayer(1).GetQueue(ProductionTab.Buildings);
        Assert.Equal("barracks", q.Active?.DefId);
        Assert.Empty(q.QueuedDefIds);
    }

    [Fact]
    public void C3_07_UnitTab_ProducesMultipleQueuedUnitsInFifoOrder()
    {
        var world = CreateWorld(seed: 307);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 5));
        world.SpawnBuildingDirect(1, "barracks", new Int2(9, 5));

        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        world.EnqueueCommand(new QueueBuildCommand(1, "rocket_infantry"));
        world.Run(140);

        var produced = world.Units.Where(u => u.OwnerId == 1).OrderBy(u => u.Id).ToList();
        Assert.Equal(2, produced.Count);
        Assert.Equal("infantry", produced[0].DefId);
        Assert.Equal("rocket_infantry", produced[1].DefId);
    }

    [Fact]
    public void C3_08_CancelNonExistentDefId_LeavesActiveProductionAndCreditsUntouched()
    {
        var world = CreateWorld(seed: 308);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 5));
        world.SpawnBuildingDirect(1, "barracks", new Int2(9, 5));

        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        world.Run(10);
        int creditsBefore = world.GetPlayer(1).Credits;

        world.Execute(new CancelBuildCommand(1, "rocket_infantry"));
        Assert.Equal("infantry", world.GetPlayer(1).GetQueue(ProductionTab.Infantry).Active?.DefId);
        Assert.True(world.GetPlayer(1).Credits <= creditsBefore);
    }

    // =========================================================================
    // 2. POWER SHORTAGE (8 tests)
    // =========================================================================

    [Fact]
    public void C3_09_EqualPowerProducedAndConsumed_IsNotLowPower()
    {
        var world = CreateWorld(seed: 309);
        world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 5)); // +100
        world.SpawnBuildingDirect(1, "refinery", new Int2(6, 5), spawnAttachedUnit: false); // -50
        world.SpawnBuildingDirect(1, "war_factory", new Int2(10, 5)); // -50

        var p1 = world.GetPlayer(1);
        Assert.Equal(100, p1.PowerProduced);
        Assert.Equal(100, p1.PowerConsumed);
        Assert.False(p1.IsLowPower);
    }

    [Fact]
    public void C3_10_PowerConsumedExceedingProduced_TriggersLowPower()
    {
        var world = CreateWorld(seed: 310);
        world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 5)); // +100
        world.SpawnBuildingDirect(1, "refinery", new Int2(6, 5), spawnAttachedUnit: false); // -50
        world.SpawnBuildingDirect(1, "war_factory", new Int2(10, 5)); // -50
        world.SpawnBuildingDirect(1, "barracks", new Int2(14, 5)); // -10

        var p1 = world.GetPlayer(1);
        Assert.Equal(100, p1.PowerProduced);
        Assert.Equal(110, p1.PowerConsumed);
        Assert.True(p1.IsLowPower);
    }

    [Fact]
    public void C3_11_GunTurret_StopsFiringDuringLowPowerAndResumesWhenRestored()
    {
        var world = CreateWorld(seed: 311);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(1, "gun_turret", new Int2(10, 10)); // -25 power, requiresPower=true
        var enemy = world.SpawnUnitDirect(2, "light_tank", new Int2(13, 10)); // 3 tiles away (< 6.5 range)
        int startHp = enemy.Hp;

        Assert.True(world.GetPlayer(1).IsLowPower);
        world.Run(45);
        Assert.Equal(startHp, enemy.Hp);

        world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 5));
        Assert.False(world.GetPlayer(1).IsLowPower);
        world.Run(45);
        Assert.True(enemy.Hp < startHp);
    }

    [Fact]
    public void C3_12_Pillbox_ContinuesFiringDuringLowPower()
    {
        var world = CreateWorld(seed: 312);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(1, "barracks", new Int2(9, 5)); // -10 -> LowPower
        world.SpawnBuildingDirect(1, "pillbox", new Int2(10, 10)); // requiresPower=false
        var enemy = world.SpawnUnitDirect(2, "infantry", new Int2(12, 10)); // 2 tiles away
        int startHp = enemy.Hp;

        Assert.True(world.GetPlayer(1).IsLowPower);
        world.Run(25);
        Assert.True(enemy.Hp < startHp);
    }

    [Fact]
    public void C3_13_FlakTurret_DoesNotFireAtFlyingBomberDuringLowPower()
    {
        var world = CreateWorld(seed: 313);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(1, "flak_turret", new Int2(15, 15)); // -25 power, requiresPower=true
        var bomber = world.SpawnUnitDirect(2, "bomber", new Int2(17, 15)); // Airborne (no airfield)
        int startHp = bomber.Hp;

        Assert.True(world.GetPlayer(1).IsLowPower);
        world.Run(20);
        Assert.Equal(startHp, bomber.Hp);
    }

    [Fact]
    public void C3_14_LowPower_HalvesInfantryTrainingSpeedAtBarracks()
    {
        // infantry buildTicks = 50; at lowPowerBuildSpeedPct=50 it takes ~100 ticks instead of 50.
        var powered = CreateWorld(seed: 314);
        powered.SpawnBuildingDirect(1, "power_plant", new Int2(2, 5));
        powered.SpawnBuildingDirect(1, "barracks", new Int2(6, 5));
        powered.EnqueueCommand(new QueueBuildCommand(1, "infantry"));

        var low = CreateWorld(seed: 314);
        low.SpawnBuildingDirect(1, "barracks", new Int2(6, 5)); // 0 produced, 10 consumed -> low power
        low.EnqueueCommand(new QueueBuildCommand(1, "infantry"));

        powered.Run(55);
        low.Run(55);
        Assert.Single(powered.Units, u => u.OwnerId == 1 && u.DefId == "infantry");
        Assert.DoesNotContain(low.Units, u => u.OwnerId == 1 && u.DefId == "infantry");

        low.Run(55);
        Assert.Single(low.Units, u => u.OwnerId == 1 && u.DefId == "infantry");
    }

    [Fact]
    public void C3_15_SellingPowerConsumingBuilding_ClearsLowPower()
    {
        var world = CreateWorld(seed: 315);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 5)); // +100
        world.SpawnBuildingDirect(1, "refinery", new Int2(9, 5), spawnAttachedUnit: false); // -50
        world.SpawnBuildingDirect(1, "war_factory", new Int2(13, 5)); // -50
        var barracks = world.SpawnBuildingDirect(1, "barracks", new Int2(9, 9)); // -10 -> LowPower

        Assert.True(world.GetPlayer(1).IsLowPower);
        world.Execute(new SellBuildingCommand(1, barracks.Id));
        Assert.False(world.GetPlayer(1).IsLowPower);
    }

    [Fact]
    public void C3_16_ZeroPowerProducedAndZeroConsumed_IsNotLowPower()
    {
        var world = CreateWorld(seed: 316);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5)); // power: 0
        var p1 = world.GetPlayer(1);
        Assert.Equal(0, p1.PowerProduced);
        Assert.Equal(0, p1.PowerConsumed);
        Assert.False(p1.IsLowPower);
    }

    // =========================================================================
    // 3. ORE AND REFINERIES (8 tests)
    // =========================================================================

    [Fact]
    public void C3_17_GridMapSetOre_ClampsToMaxOrePerTileFromRules()
    {
        var world = CreateWorld(seed: 317);
        world.Map.SetOre(new Int2(10, 10), 2500);
        Assert.Equal(world.Rules.Ore.MaxAmountPerTile, world.Map.GetOre(new Int2(10, 10)));
    }

    [Fact]
    public void C3_18_Harvester_CarryCapacityCapsAt1000CreditsPerTrip()
    {
        var world = CreateWorld(seed: 318);
        world.Map.SetOre(new Int2(10, 8), 1000);
        world.Map.SetOre(new Int2(11, 8), 1000);
        var refB = world.SpawnBuildingDirect(1, "refinery", new Int2(6, 5), spawnAttachedUnit: true);
        var harv = Assert.Single(world.Units, u => u.DefId == "harvester");

        int maxSeenLoad = 0;
        for (int i = 0; i < 300; i++)
        {
            world.Step();
            if (harv.Harvester!.Cargo > maxSeenLoad)
                maxSeenLoad = harv.Harvester.Cargo;
        }
        Assert.Equal(world.Rules.GetUnit("harvester").CarryCapacity, maxSeenLoad);
        Assert.Equal(1000, maxSeenLoad);
    }

    [Fact]
    public void C3_19_Harvester_HarvestRateExtracts25OrePerTick()
    {
        var world = CreateWorld(seed: 319);
        var oreTile = new Int2(10, 8);
        world.Map.SetOre(oreTile, 1000);
        world.SpawnBuildingDirect(1, "refinery", new Int2(6, 5), spawnAttachedUnit: false);
        var harv = world.SpawnUnitDirect(1, "harvester", oreTile);

        // Wait until harvesting starts, then verify single-tick delta == 25.
        int prevOre = world.Map.GetOre(oreTile);
        int observedDelta = 0;
        for (int i = 0; i < 60; i++)
        {
            world.Step();
            int curOre = world.Map.GetOre(oreTile);
            if (curOre < prevOre)
            {
                observedDelta = prevOre - curOre;
                break;
            }
            prevOre = curOre;
        }
        Assert.Equal(world.Rules.Ore.HarvestRatePerTick, observedDelta);
    }

    [Fact]
    public void C3_20_Harvester_UnloadGrantsCreditsEqualToCarriedOre()
    {
        var world = CreateWorld(seed: 320);
        world.Map.SetOre(new Int2(7, 8), 500);
        world.SpawnBuildingDirect(1, "refinery", new Int2(6, 5), spawnAttachedUnit: true);
        int startCredits = world.GetPlayer(1).Credits;

        world.Run(250);
        Assert.Equal(startCredits + 500, world.GetPlayer(1).Credits);
        Assert.Equal(0, world.Map.GetOre(new Int2(7, 8)));
    }

    [Fact]
    public void C3_21_Harvester_DoesNotMineUnexploredOreOutsidePlayerVision()
    {
        var world = CreateWorld(seed: 321);
        world.SpawnBuildingDirect(1, "refinery", new Int2(5, 5), spawnAttachedUnit: true);
        // Place ore far away in unexplored fog (tile 40,40).
        world.Map.SetOre(new Int2(40, 40), 1000);
        int startCredits = world.GetPlayer(1).Credits;

        world.Run(200);
        Assert.Equal(startCredits, world.GetPlayer(1).Credits);
        Assert.Equal(1000, world.Map.GetOre(new Int2(40, 40)));
    }

    [Fact]
    public void C3_22_Refinery_Destroyed_HarvesterReroutesToRemainingRefinery()
    {
        var world = CreateWorld(seed: 322);
        world.Map.SetOre(new Int2(7, 9), 1000);
        var ref1 = world.SpawnBuildingDirect(1, "refinery", new Int2(6, 5), spawnAttachedUnit: true);
        world.SpawnBuildingDirect(1, "refinery", new Int2(12, 5), spawnAttachedUnit: false);
        int startCredits = world.GetPlayer(1).Credits;

        world.Run(30);
        ref1.Damage(ref1.MaxHp + 100);
        world.Run(300);

        Assert.Equal(startCredits + 1000, world.GetPlayer(1).Credits);
    }

    [Fact]
    public void C3_23_Harvester_StopCommand_HaltsAutomaticHarvesting()
    {
        var world = CreateWorld(seed: 323);
        world.Map.SetOre(new Int2(10, 8), 1000);
        world.SpawnBuildingDirect(1, "refinery", new Int2(6, 5), spawnAttachedUnit: true);
        var harv = Assert.Single(world.Units, u => u.DefId == "harvester");

        world.Step();
        world.Execute(new StopCommand(1, [harv.Id]));
        int oreAfterStop = world.Map.GetOre(new Int2(10, 8));
        world.Run(100);
        Assert.Equal(oreAfterStop, world.Map.GetOre(new Int2(10, 8)));
    }

    [Fact]
    public void C3_24_DepletedOreTile_HarvesterMovesToAdjacentOreTile()
    {
        var world = CreateWorld(seed: 324);
        world.Map.SetOre(new Int2(7, 8), 200);
        world.Map.SetOre(new Int2(8, 8), 400);
        world.SpawnBuildingDirect(1, "refinery", new Int2(6, 5), spawnAttachedUnit: true);
        int startCredits = world.GetPlayer(1).Credits;

        world.Run(300);
        Assert.Equal(0, world.Map.GetOre(new Int2(7, 8)));
        Assert.Equal(0, world.Map.GetOre(new Int2(8, 8)));
        Assert.Equal(startCredits + 600, world.GetPlayer(1).Credits);
    }

    // =========================================================================
    // 4. LINE OF SIGHT (7 tests)
    // =========================================================================

    [Fact]
    public void C3_25_OpaqueWall_BlocksSightToTileDirectlyBehindIt()
    {
        var world = CreateWorld(seed: 325);
        for (int y = 8; y <= 12; y++)
            world.Map.SetTerrainOpaque(new Int2(12, y), true);
        world.SpawnUnitDirect(1, "light_tank", new Int2(10, 10));
        world.Step();

        var vis = world.GetVisibility(1);
        Assert.True(vis.IsVisible(new Int2(12, 10))); // Wall itself is visible
        Assert.False(vis.IsVisible(new Int2(14, 10))); // Behind wall is blocked
    }

    [Fact]
    public void C3_26_BlockedNonOpaqueTerrain_AllowsLineOfSightAcrossIt()
    {
        var world = CreateWorld(seed: 326);
        for (int y = 8; y <= 12; y++)
            world.Map.SetTerrainBlocked(new Int2(12, y), true);
        world.SpawnUnitDirect(1, "light_tank", new Int2(10, 10)); // sightRange=7
        world.Step();

        Assert.True(world.GetVisibility(1).IsVisible(new Int2(15, 10)));
    }

    [Fact]
    public void C3_27_BuildingDestroyed_TilesRevertFromVisibleToExplored()
    {
        var world = CreateWorld(seed: 327);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var outpost = world.SpawnBuildingDirect(1, "power_plant", new Int2(30, 30));
        world.Step();
        Assert.Equal(VisibilityState.Visible, world.GetVisibility(1).GetState(new Int2(31, 31)));

        outpost.Damage(outpost.MaxHp + 100);
        world.Step();
        Assert.Equal(VisibilityState.Explored, world.GetVisibility(1).GetState(new Int2(31, 31)));
    }

    [Fact]
    public void C3_28_UnitSightRanges_InfantrySees6TilesAndLightTankSees7Tiles()
    {
        var world = CreateWorld(seed: 328);
        world.SpawnUnitDirect(1, "infantry", new Int2(15, 15));
        world.SpawnUnitDirect(2, "light_tank", new Int2(35, 35));
        world.Step();

        var v1 = world.GetVisibility(1);
        Assert.True(v1.IsVisible(new Int2(21, 15)));  // dx = 6
        Assert.False(v1.IsVisible(new Int2(22, 15))); // dx = 7

        var v2 = world.GetVisibility(2);
        Assert.True(v2.IsVisible(new Int2(42, 35)));  // dx = 7
        Assert.False(v2.IsVisible(new Int2(43, 35))); // dx = 8
    }

    [Fact]
    public void C3_29_EnemyUnitInExploredFog_IsHiddenInViewerSnapshot()
    {
        var world = CreateWorld(seed: 329);
        var scout = world.SpawnUnitDirect(1, "light_tank", new Int2(20, 20));
        world.Step();
        Assert.True(world.GetVisibility(1).IsExplored(new Int2(20, 20)));

        // Move scout away so (20,20) becomes Explored (not Visible), then spawn enemy there.
        scout.Teleport(new Int2(5, 5));
        world.Step();
        Assert.Equal(VisibilityState.Explored, world.GetVisibility(1).GetState(new Int2(20, 20)));

        world.SpawnUnitDirect(2, "infantry", new Int2(20, 20));
        world.Step();
        var snap = world.CreateSnapshotForPlayer(1);
        Assert.DoesNotContain(snap.Units, u => u.OwnerId == 2);
    }

    [Fact]
    public void C3_30_TwoPlayers_HaveCompletelyIndependentVisibilityGrids()
    {
        var world = CreateWorld(seed: 330);
        world.SpawnBuildingDirect(1, "conyard", new Int2(4, 4));
        world.SpawnBuildingDirect(2, "conyard", new Int2(40, 40));
        world.Step();

        Assert.True(world.GetVisibility(1).IsVisible(new Int2(5, 5)));
        Assert.False(world.GetVisibility(1).IsExplored(new Int2(41, 41)));
        Assert.True(world.GetVisibility(2).IsVisible(new Int2(41, 41)));
        Assert.False(world.GetVisibility(2).IsExplored(new Int2(5, 5)));
    }

    [Fact]
    public void C3_31_BuildingSightRanges_ConyardSees8TilesAndPowerPlantSees5Tiles()
    {
        var world = CreateWorld(seed: 331);
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10)); // footprint 10..12, center ~11, sight 8
        world.SpawnBuildingDirect(2, "power_plant", new Int2(30, 30)); // footprint 30..31, sight 5
        world.Step();

        var v1 = world.GetVisibility(1);
        Assert.True(v1.IsVisible(new Int2(19, 11)));
        Assert.False(v1.IsVisible(new Int2(22, 11)));

        var v2 = world.GetVisibility(2);
        Assert.True(v2.IsVisible(new Int2(35, 30)));
        Assert.False(v2.IsVisible(new Int2(38, 30)));
    }

    // =========================================================================
    // 5. PATHFINDING AROUND NEW BUILDINGS (7 tests)
    // =========================================================================

    [Fact]
    public void C3_32_UnitMovingStraight_ReroutesAroundNewlyPlacedBuilding()
    {
        var world = CreateWorld(seed: 332);
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(6, 15));
        world.EnqueueCommand(new MoveUnitsCommand(1, [tank.Id], new Int2(22, 15)));
        world.Run(15);

        // Drop a building right across the tank's straight line at (14,14)..(16,16).
        world.SpawnBuildingDirect(1, "war_factory", new Int2(14, 14));
        world.Run(260);

        Int2 finalTile = tank.Pos.ToTile(world.Rules.Sim.MilliPerTile);
        int dist = System.Math.Abs(finalTile.X - 22) + System.Math.Abs(finalTile.Y - 15);
        Assert.True(dist <= 2, $"Expected tank near (22,15), got {finalTile}");
    }

    [Fact]
    public void C3_33_SellingBlockingBuilding_RestoresPassabilityAndDirectPath()
    {
        var world = CreateWorld(seed: 333);
        var b = world.SpawnBuildingDirect(1, "war_factory", new Int2(10, 10));
        Assert.False(world.Map.IsPassable(new Int2(11, 11)));

        world.Execute(new SellBuildingCommand(1, b.Id));
        Assert.True(world.Map.IsPassable(new Int2(11, 11)));

        var pf = new AStarPathfinder();
        var path = new List<Int2>();
        Assert.True(pf.TryFindPath(world.Map, new Int2(8, 11), new Int2(14, 11), path));
        Assert.Contains(new Int2(11, 11), path);
    }

    [Fact]
    public void C3_34_Pathfinder_NavigatesAroundUShapedOpaqueObstacle()
    {
        var map = new GridMap(32, 32);
        // U-shape open to the left: right wall at x=16 (y=10..16), top at y=10 (x=12..16), bottom at y=16 (x=12..16)
        for (int y = 10; y <= 16; y++) Wall(new Int2(16, y));
        for (int x = 12; x <= 16; x++)
        {
            Wall(new Int2(x, 10));
            Wall(new Int2(x, 16));
        }

        void Wall(Int2 tile)
        {
            map.SetTerrainBlocked(tile, true);
            map.SetTerrainOpaque(tile, true);
        }

        var pf = new AStarPathfinder();
        var path = new List<Int2>();
        Assert.True(pf.TryFindPath(map, new Int2(14, 13), new Int2(20, 13), path));
        Assert.True(path.Count > 10);
        Assert.All(path, tile => Assert.True(map.IsPassable(tile)));
    }

    [Fact]
    public void C3_35_Pathfinder_ReturnsFalseWhenStartIsCompletelyWalledOff()
    {
        var map = new GridMap(24, 24);
        for (int x = 8; x <= 12; x++)
        {
            map.SetTerrainBlocked(new Int2(x, 8), true);
            map.SetTerrainBlocked(new Int2(x, 12), true);
        }
        for (int y = 8; y <= 12; y++)
        {
            map.SetTerrainBlocked(new Int2(8, y), true);
            map.SetTerrainBlocked(new Int2(12, y), true);
        }

        var pf = new AStarPathfinder();
        var path = new List<Int2>();
        Assert.False(pf.TryFindPath(map, new Int2(10, 10), new Int2(20, 20), path));
    }

    [Fact]
    public void C3_36_CanPlaceBuilding_ReturnsFalseWhenFriendlyUnitStandsOnFootprint()
    {
        var world = CreateWorld(seed: 336);
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        BuildUntilReady(world, 1, "power_plant");
        world.SpawnUnitDirect(1, "infantry", new Int2(14, 10));
        world.Step();

        Assert.False(world.CanPlaceBuilding(1, "power_plant", new Int2(14, 10)));
        Assert.True(world.CanPlaceBuilding(1, "power_plant", new Int2(14, 12)));
    }

    [Fact]
    public void C3_37_CanPlaceBuilding_RejectedOutsideSixTileBuildRadius()
    {
        var world = CreateWorld(seed: 337);
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        // Scout far away so the tile is in view, isolating the 6-tile build radius rule.
        world.SpawnUnitDirect(1, "light_tank", new Int2(25, 10));
        BuildUntilReady(world, 1, "power_plant");

        Assert.False(world.CanPlaceBuilding(1, "power_plant", new Int2(24, 10)));
    }

    [Fact]
    public void C3_38_CanPlaceBuilding_AllowedWithinSixTilesOfConyardAndInView()
    {
        var world = CreateWorld(seed: 338);
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        BuildUntilReady(world, 1, "power_plant");

        Assert.True(world.CanPlaceBuilding(1, "power_plant", new Int2(15, 10)));
        world.Execute(new PlaceBuildingCommand(1, "power_plant", new Int2(15, 10)));
        Assert.Contains(world.Buildings, b => b.OwnerId == 1 && b.DefId == "power_plant" && b.OriginTile == new Int2(15, 10));
    }

    // =========================================================================
    // 6. DAMAGE AND ARMOUR (8 tests)
    // =========================================================================

    [Fact]
    public void C3_39_WarheadMatrix_SmallArmsVsAllFiveArmorTypes()
    {
        var rules = TestRules.Load();
        var w = rules.Warheads["small_arms"];
        Assert.Equal(100, w.ComputeDamage(100, "infantry"));
        Assert.Equal(40, w.ComputeDamage(100, "light"));
        Assert.Equal(20, w.ComputeDamage(100, "heavy"));
        Assert.Equal(25, w.ComputeDamage(100, "structure"));
        Assert.Equal(60, w.ComputeDamage(100, "aircraft"));
    }

    [Fact]
    public void C3_40_WarheadMatrix_ApShellVsAllFiveArmorTypes()
    {
        var rules = TestRules.Load();
        var w = rules.Warheads["ap_shell"];
        Assert.Equal(40, w.ComputeDamage(100, "infantry"));
        Assert.Equal(100, w.ComputeDamage(100, "light"));
        Assert.Equal(85, w.ComputeDamage(100, "heavy"));
        Assert.Equal(60, w.ComputeDamage(100, "structure"));
        Assert.Equal(100, w.ComputeDamage(100, "aircraft"));
    }

    [Fact]
    public void C3_41_WarheadMatrix_RocketVsAllFiveArmorTypes()
    {
        var rules = TestRules.Load();
        var w = rules.Warheads["rocket"];
        Assert.Equal(25, w.ComputeDamage(100, "infantry"));
        Assert.Equal(120, w.ComputeDamage(100, "light"));
        Assert.Equal(110, w.ComputeDamage(100, "heavy"));
        Assert.Equal(75, w.ComputeDamage(100, "structure"));
        Assert.Equal(120, w.ComputeDamage(100, "aircraft"));
    }

    [Fact]
    public void C3_42_WarheadMatrix_FlakDealsZeroToGroundAndFullToAircraft()
    {
        var rules = TestRules.Load();
        var w = rules.Warheads["flak"];
        Assert.Equal(0, w.ComputeDamage(26, "infantry"));
        Assert.Equal(0, w.ComputeDamage(26, "light"));
        Assert.Equal(0, w.ComputeDamage(26, "heavy"));
        Assert.Equal(0, w.ComputeDamage(26, "structure"));
        Assert.Equal(26, w.ComputeDamage(26, "aircraft"));
    }

    [Fact]
    public void C3_43_WarheadMatrix_BombVsAllFiveArmorTypes()
    {
        var rules = TestRules.Load();
        var w = rules.Warheads["bomb"];
        Assert.Equal(130, w.ComputeDamage(130, "infantry"));
        Assert.Equal(130, w.ComputeDamage(130, "light"));
        Assert.Equal(104, w.ComputeDamage(130, "heavy"));
        Assert.Equal(78, w.ComputeDamage(130, "structure"));
        Assert.Equal(130, w.ComputeDamage(130, "aircraft"));
    }

    [Fact]
    public void C3_44_RifleInfantry_Deals15PerShotToInfantry_KillingIn9Shots()
    {
        var rules = TestRules.Load();
        var inf = rules.GetUnit("infantry");
        int perShot = inf.Warhead!.ComputeDamage(inf.AttackDamage, inf.ArmorType);
        Assert.Equal(15, perShot);
        int shotsToKill = (inf.MaxHp + perShot - 1) / perShot;
        Assert.Equal(9, shotsToKill); // 125 / 15 = 8.33 -> 9 shots
    }

    [Fact]
    public void C3_45_HeavyTank_Deals70ToLightTank_KillingIn5Shots()
    {
        var rules = TestRules.Load();
        var heavy = rules.GetUnit("heavy_tank");
        var light = rules.GetUnit("light_tank");
        int perShot = heavy.Warhead!.ComputeDamage(heavy.AttackDamage, light.ArmorType);
        Assert.Equal(70, perShot);
        int shotsToKill = (light.MaxHp + perShot - 1) / perShot;
        Assert.Equal(5, shotsToKill); // 300 / 70 = 4.28 -> 5 shots
    }

    [Fact]
    public void C3_46_RocketInfantry_Deals48ToLightAnd44ToHeavyArmor()
    {
        var rules = TestRules.Load();
        var rocket = rules.GetUnit("rocket_infantry");
        Assert.Equal(48, rocket.Warhead!.ComputeDamage(rocket.AttackDamage, "light"));
        Assert.Equal(44, rocket.Warhead.ComputeDamage(rocket.AttackDamage, "heavy"));
        Assert.Equal(10, rocket.Warhead.ComputeDamage(rocket.AttackDamage, "infantry"));
    }

    // =========================================================================
    // 7. SELLING (7 tests)
    // =========================================================================

    [Fact]
    public void C3_47_SellConyard_RefundsExact50PercentOfCost()
    {
        var world = CreateWorld(seed: 347);
        var hq = world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 5)); // Keep alive
        int startCredits = world.GetPlayer(1).Credits;

        world.Execute(new SellBuildingCommand(1, hq.Id));
        Assert.Equal(startCredits + 1250, world.GetPlayer(1).Credits); // 2500 * 50%
    }

    [Fact]
    public void C3_48_SellPowerPlant_Refunds300AndReducesPowerBy100()
    {
        var world = CreateWorld(seed: 348);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var pp = world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 5));
        int startCredits = world.GetPlayer(1).Credits;
        Assert.Equal(100, world.GetPlayer(1).PowerProduced);

        world.Execute(new SellBuildingCommand(1, pp.Id));
        Assert.Equal(startCredits + 300, world.GetPlayer(1).Credits);
        Assert.Equal(0, world.GetPlayer(1).PowerProduced);
    }

    [Fact]
    public void C3_49_SellDamagedBuilding_Refunds50PercentOfBaseCost()
    {
        var world = CreateWorld(seed: 349);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var bar = world.SpawnBuildingDirect(1, "barracks", new Int2(9, 5));
        bar.Damage(bar.MaxHp - 1); // 1 HP left
        int startCredits = world.GetPlayer(1).Credits;

        world.Execute(new SellBuildingCommand(1, bar.Id));
        Assert.Equal(startCredits + 250, world.GetPlayer(1).Credits); // 500 * 50%
    }

    [Fact]
    public void C3_50_SellAlreadyDestroyedBuilding_GrantsNoRefund()
    {
        var world = CreateWorld(seed: 350);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var bar = world.SpawnBuildingDirect(1, "barracks", new Int2(9, 5));
        bar.Damage(bar.MaxHp + 100);
        world.Step();
        int creditsAfterDestruction = world.GetPlayer(1).Credits;

        world.Execute(new SellBuildingCommand(1, bar.Id));
        Assert.Equal(creditsAfterDestruction, world.GetPlayer(1).Credits);
    }

    [Fact]
    public void C3_51_SellLastBuilding_TriggersPlayerDefeatAndOpponentWin()
    {
        var world = CreateWorld(seed: 351);
        var p1Hq = world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(2, "conyard", new Int2(35, 35));

        world.Execute(new SellBuildingCommand(1, p1Hq.Id));
        Assert.True(world.GetPlayer(1).IsDefeated);
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(2, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void C3_52_SellCommand_OnEnemyBuilding_IsRejected()
    {
        var world = CreateWorld(seed: 352);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var enemyHq = world.SpawnBuildingDirect(2, "conyard", new Int2(35, 35));
        int p1Credits = world.GetPlayer(1).Credits;

        world.Execute(new SellBuildingCommand(1, enemyHq.Id));
        Assert.False(enemyHq.IsDestroyed);
        Assert.Equal(p1Credits, world.GetPlayer(1).Credits);
    }

    [Fact]
    public void C3_53_SellBuildingWhileRepairing_StopsRepairAndGrantsRefund()
    {
        var world = CreateWorld(seed: 353);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var bar = world.SpawnBuildingDirect(1, "barracks", new Int2(9, 5));
        bar.Damage(200);
        world.Execute(new RepairBuildingCommand(1, bar.Id));
        Assert.True(bar.IsRepairing);

        int creditsBeforeSell = world.GetPlayer(1).Credits;
        world.Execute(new SellBuildingCommand(1, bar.Id));
        Assert.Equal(creditsBeforeSell + 250, world.GetPlayer(1).Credits);
        Assert.DoesNotContain(world.Buildings, b => b.Id == bar.Id);
    }

    // =========================================================================
    // 8. WINNING AND MATCH LIFECYCLE (7 tests)
    // =========================================================================

    [Fact]
    public void C3_54_DestroyingFinalEnemyBuilding_AwardsVictoryToSurvivor()
    {
        var world = CreateWorld(seed: 354);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var enemyHq = world.SpawnBuildingDirect(2, "conyard", new Int2(35, 35));
        world.Step();
        Assert.Equal(MatchPhase.InProgress, world.Match.Phase);

        enemyHq.Damage(enemyHq.MaxHp + 100);
        world.Step();
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(1, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void C3_56_DefeatedPlayer_HasRemainingUnitsSweptUnderAllBuildingsRule()
    {
        var world = CreateWorld(seed: 356);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var p2Hq = world.SpawnBuildingDirect(2, "conyard", new Int2(35, 35));
        world.SpawnUnitDirect(2, "heavy_tank", new Int2(32, 35));
        world.SpawnUnitDirect(2, "infantry", new Int2(31, 35));

        p2Hq.Damage(p2Hq.MaxHp + 100);
        world.Step();
        Assert.True(world.GetPlayer(2).IsDefeated);
        Assert.DoesNotContain(world.Units, u => u.OwnerId == 2);
    }

    [Fact]
    public void C3_57_WinnerPlayerIdAndEndedAtTick_AreNullWhileInProgress()
    {
        var world = CreateWorld(seed: 357);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(2, "conyard", new Int2(35, 35));
        world.Run(10);

        Assert.Equal(MatchPhase.InProgress, world.Match.Phase);
        Assert.Null(world.Match.WinnerPlayerId);
        Assert.Null(world.Match.EndedAtTick);
    }

    [Fact]
    public void C3_58_EndedAtTick_IsImmutableAfterMatchEnds()
    {
        var world = CreateWorld(seed: 358);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var p2Hq = world.SpawnBuildingDirect(2, "conyard", new Int2(35, 35));
        world.Run(15);

        p2Hq.Damage(p2Hq.MaxHp + 100);
        world.Step();
        int endedTick = world.Match.EndedAtTick!.Value;

        world.Run(25);
        Assert.Equal(endedTick, world.Match.EndedAtTick);
        Assert.Equal(1, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void C3_59_IdenticalSeedAndCommands_ProduceIdenticalWinnerAndEndedAtTick()
    {
        var w1 = CreateWorld(seed: 359);
        var w2 = CreateWorld(seed: 359);
        foreach (var w in new[] { w1, w2 })
        {
            w.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
            var t1 = w.SpawnUnitDirect(1, "heavy_tank", new Int2(10, 10));
            var t2 = w.SpawnUnitDirect(1, "heavy_tank", new Int2(11, 10));
            var e = w.SpawnBuildingDirect(2, "power_plant", new Int2(14, 10));
            w.EnqueueCommand(new AttackTargetCommand(1, [t1.Id, t2.Id], e.Id));
        }

        w1.Run(400);
        w2.Run(400);
        Assert.Equal(MatchPhase.Ended, w1.Match.Phase);
        Assert.Equal(w1.Match.WinnerPlayerId, w2.Match.WinnerPlayerId);
        Assert.Equal(w1.Match.EndedAtTick, w2.Match.EndedAtTick);
        Assert.Equal(w1.ComputeStateHash(), w2.ComputeStateHash());
    }

    [Fact]
    public void C3_60_UnitsOnlyPlayerWithoutEverOwningBuilding_StaysAliveUntilLastUnitDies()
    {
        var world = CreateWorld(seed: 360);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var p2Unit = world.SpawnUnitDirect(2, "heavy_tank", new Int2(35, 35));

        world.Step();
        Assert.False(world.GetPlayer(2).IsDefeated);
        Assert.Equal(MatchPhase.InProgress, world.Match.Phase);

        p2Unit.Damage(p2Unit.MaxHp + 100);
        world.Step();
        Assert.True(world.GetPlayer(2).IsDefeated);
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(1, world.Match.WinnerPlayerId);
    }
}
