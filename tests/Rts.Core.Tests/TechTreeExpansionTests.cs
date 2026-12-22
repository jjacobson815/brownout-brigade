using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>Milestone 2: heavy_tank, the Defenses queue, and the multi-producer speed bonus.</summary>
public sealed class TechTreeExpansionTests
{
    [Fact]
    public void HeavyTank_IsLockedWithoutWarFactory_AndBuiltThroughVehicleQueue()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "power_plant", new Int2(5, 5));
        var player = world.GetPlayer(1);

        Assert.False(world.CreateSnapshot().GetPlayer(1)!.AvailableUnits.Single(u => u.DefId == "heavy_tank").IsUnlocked);
        world.Execute(new QueueBuildCommand(1, "heavy_tank"));
        Assert.Null(player.VehicleQueue.Active);

        world.SpawnBuildingDirect(1, "war_factory", new Int2(15, 10));
        var item = world.CreateSnapshot().GetPlayer(1)!.AvailableUnits.Single(u => u.DefId == "heavy_tank");
        Assert.True(item.IsUnlocked);
        Assert.Equal(ProductionTab.Vehicles, item.Tab);

        int before = player.Credits;
        world.EnqueueCommand(new QueueBuildCommand(1, "heavy_tank"));
        world.Run(129);
        Assert.Empty(world.Units);
        world.Step();

        Assert.Equal("heavy_tank", Assert.Single(world.Units).DefId);
        Assert.Equal(900, before - player.Credits);
    }

    [Theory]
    [InlineData("heavy_tank", "light_tank", 70)]
    [InlineData("heavy_tank", "heavy_tank", 59)]
    [InlineData("infantry", "heavy_tank", 3)]
    [InlineData("rocket_infantry", "heavy_tank", 44)]
    public void HeavyTank_DamageFollowsArmorMatrix(string attackerDef, string targetDef, int expectedDamage)
    {
        var world = new SimWorld(TestRules.Load());
        var attacker = world.SpawnUnitDirect(1, attackerDef, new Int2(10, 10));
        var target = world.SpawnUnitDirect(2, targetDef, new Int2(13, 10));
        attacker.PreAim(target.Pos);

        world.Step();

        Assert.Equal(expectedDamage, world.LastTickAttacks.Single(a => a.AttackerId == attacker.Id).Damage);
        Assert.Equal(expectedDamage, target.MaxHp - target.Hp);
    }

    [Fact]
    public void HeavyTank_TakesLessSmallArmsDamageThanLightTank()
    {
        var rules = TestRules.Load();
        var rifle = rules.GetUnit("infantry");

        Assert.True(rifle.DamageAgainst(rules.GetUnit("heavy_tank").ArmorType) <
                    rifle.DamageAgainst(rules.GetUnit("light_tank").ArmorType));
    }

    [Fact]
    public void DefensesQueue_BuildsInParallelWithBuildings_AndPlacesIndependently()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(14, 10));
        world.SpawnBuildingDirect(1, "barracks", new Int2(14, 13));
        var player = world.GetPlayer(1);

        // Snapshot reports defenses under Defenses tab and normal structures under Buildings tab
        var snapBefore = world.CreateSnapshot().GetPlayer(1)!;
        Assert.Equal(ProductionTab.Defenses, snapBefore.AvailableBuildings.Single(b => b.DefId == "pillbox").Tab);
        Assert.Equal(ProductionTab.Defenses, snapBefore.AvailableBuildings.Single(b => b.DefId == "gun_turret").Tab);
        Assert.Equal(ProductionTab.Buildings, snapBefore.AvailableBuildings.Single(b => b.DefId == "power_plant").Tab);

        // Queue a regular building and a defense simultaneously
        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        world.EnqueueCommand(new QueueBuildCommand(1, "pillbox"));
        world.Step();

        Assert.Equal("power_plant", player.BuildingQueue.Active?.DefId);
        Assert.Equal("pillbox", player.DefenseQueue.Active?.DefId);

        // Cannot queue a second defense while one is active
        world.Execute(new QueueBuildCommand(1, "gun_turret"));
        Assert.Equal("pillbox", player.DefenseQueue.Active?.DefId);
        Assert.Empty(player.DefenseQueue.QueuedDefIds);

        // Pillbox takes 80 ticks (2 already elapsed), power_plant takes 100 ticks
        world.Run(78);
        Assert.True(player.DefenseQueue.Active!.IsReady);
        Assert.False(player.BuildingQueue.Active!.IsReady);

        // Finish power_plant too so both queues hold READY structures at the same time
        world.Run(20);
        Assert.True(player.DefenseQueue.Active!.IsReady);
        Assert.True(player.BuildingQueue.Active!.IsReady);
        Assert.True(world.CanPlaceBuilding(1, "pillbox", new Int2(8, 10)));
        Assert.True(world.CanPlaceBuilding(1, "power_plant", new Int2(7, 13)));

        // Snapshot reflects DefenseQueue state
        var snapReady = world.CreateSnapshot().GetPlayer(1)!;
        Assert.Equal("pillbox", snapReady.DefenseQueue.ActiveDefId);
        Assert.True(snapReady.DefenseQueue.IsReady);

        // Placing pillbox consumes only DefenseQueue, leaving BuildingQueue ready
        world.Execute(new PlaceBuildingCommand(1, "pillbox", new Int2(8, 10)));
        Assert.Null(player.DefenseQueue.Active);
        Assert.True(player.BuildingQueue.Active!.IsReady);
        Assert.Contains(world.Buildings, b => b.DefId == "pillbox" && b.OriginTile == new Int2(8, 10));

        // Placing power_plant consumes BuildingQueue
        world.Execute(new PlaceBuildingCommand(1, "power_plant", new Int2(7, 13)));
        Assert.Null(player.BuildingQueue.Active);
        Assert.Contains(world.Buildings, b => b.DefId == "power_plant" && b.OriginTile == new Int2(7, 13));
    }

    [Fact]
    public void DefensesQueue_CancelRefundsSpentCredits()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(14, 10));
        world.SpawnBuildingDirect(1, "barracks", new Int2(14, 13));
        var player = world.GetPlayer(1);
        int startCredits = player.Credits;

        world.EnqueueCommand(new QueueBuildCommand(1, "gun_turret"));
        world.Run(40);
        Assert.True(player.DefenseQueue.Active!.SpentCredits > 0);
        Assert.True(player.Credits < startCredits);

        world.Execute(new CancelBuildCommand(1, "gun_turret"));
        Assert.Null(player.DefenseQueue.Active);
        Assert.Equal(startCredits, player.Credits);
    }

    [Fact]
    public void DefensesQueue_PrerequisiteLoss_RefundsAndClearsActiveDefense()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(14, 10));
        var barracks = world.SpawnBuildingDirect(1, "barracks", new Int2(14, 13));
        var player = world.GetPlayer(1);
        int startCredits = player.Credits;

        world.EnqueueCommand(new QueueBuildCommand(1, "pillbox"));
        world.Run(30);
        Assert.Equal("pillbox", player.DefenseQueue.Active?.DefId);
        Assert.True(player.Credits < startCredits);

        // Destroy barracks (prerequisite for pillbox)
        barracks.Damage(barracks.Hp);
        world.Step();

        Assert.Null(player.DefenseQueue.Active);
        Assert.Equal(startCredits, player.Credits);
    }

    [Fact]
    public void DefensesQueue_DeterministicStateHash_MatchesAcrossTwinRuns()
    {
        static ulong RunScenario()
        {
            var world = new SimWorld(TestRules.Load(), seed: 42);
            world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
            world.SpawnBuildingDirect(1, "power_plant", new Int2(14, 10));
            world.SpawnBuildingDirect(1, "barracks", new Int2(14, 13));
            world.EnqueueCommand(new QueueBuildCommand(1, "pillbox"));
            world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
            world.Run(80);
            world.Execute(new PlaceBuildingCommand(1, "pillbox", new Int2(8, 10)));
            world.Run(25);
            return world.ComputeStateHash();
        }

        Assert.Equal(RunScenario(), RunScenario());
    }

    [Fact]
    public void RulesValidation_RejectsUnknownBuildingCategory()
    {
        var ex = Assert.Throws<RulesValidationException>(() =>
            TestRules.LoadWith("\"category\": \"defense\"", "\"category\": \"fortress\""));
        Assert.Contains("fortress", ex.Message);
    }

    [Theory]
    [InlineData(1, 100)] // 100% speed -> 100 ticks
    [InlineData(2, 80)]  // 125% speed -> 80 ticks
    [InlineData(5, 50)]  // 200% speed (at cap) -> 50 ticks
    [InlineData(6, 50)]  // capped at +100% -> still 50 ticks
    public void MultiProducerBonus_ScalesVehicleBuildSpeed_AndRespectsCap(int warFactoryCount, int expectedTicks)
    {
        var world = new SimWorld(TestRules.Load());
        // Plenty of power for up to 6 war factories (6 * 50 = 300 power)
        for (int i = 0; i < 4; i++)
        {
            world.SpawnBuildingDirect(1, "power_plant", new Int2(2 + i * 3, 2));
        }
        for (int i = 0; i < warFactoryCount; i++)
        {
            world.SpawnBuildingDirect(1, "war_factory", new Int2(2 + i * 4, 10));
        }
        // Enemy war factory must not affect player 1's speed
        world.SpawnBuildingDirect(2, "war_factory", new Int2(40, 40));

        world.EnqueueCommand(new QueueBuildCommand(1, "light_tank"));
        world.Run(expectedTicks - 1);
        Assert.Empty(world.Units);

        world.Step();
        Assert.Equal("light_tank", Assert.Single(world.Units).DefId);
    }

    [Fact]
    public void MultiProducerBonus_AppliesToBarracksInfantryProduction()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 2));
        world.SpawnBuildingDirect(1, "barracks", new Int2(10, 10));
        world.SpawnBuildingDirect(1, "barracks", new Int2(14, 10));

        // Infantry buildTicks = 50 (5000 progress); 2 barracks -> 125/tick -> 40 ticks
        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        world.Run(39);
        Assert.Empty(world.Units);
        world.Step();
        Assert.Equal("infantry", Assert.Single(world.Units).DefId);
    }

    [Fact]
    public void MultiProducerBonus_StacksWithLowPowerPenalty()
    {
        var world = new SimWorld(TestRules.Load());
        // No power plants: 2 war factories draw 100 power -> low power (50% base) * 125% = 62/tick
        world.SpawnBuildingDirect(1, "war_factory", new Int2(10, 10));
        world.SpawnBuildingDirect(1, "war_factory", new Int2(15, 10));
        Assert.True(world.GetPlayer(1).IsLowPower);

        // TargetProgress = 10000; ceil(10000 / 62) = 162 ticks
        world.EnqueueCommand(new QueueBuildCommand(1, "light_tank"));
        world.Run(161);
        Assert.Empty(world.Units);
        world.Step();
        Assert.Equal("light_tank", Assert.Single(world.Units).DefId);
    }

    [Fact]
    public void MultiProducerBonus_DropsImmediatelyWhenExtraProducerIsDestroyed()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 2));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(5, 2));
        world.SpawnBuildingDirect(1, "war_factory", new Int2(10, 10));
        var extraFactory = world.SpawnBuildingDirect(1, "war_factory", new Int2(15, 10));

        // 40 ticks at 125/tick = 5000 progress
        world.EnqueueCommand(new QueueBuildCommand(1, "light_tank"));
        world.Run(40);
        Assert.Equal(5000, world.GetPlayer(1).VehicleQueue.Active!.Progress);

        // Destroy the 2nd war factory; sweep runs at end of tick 41, wait:
        // Damage before tick 41 -> CountProducerBuildings skips IsDestroyed immediately on tick 41!
        extraFactory.Damage(extraFactory.Hp);

        // Remaining 5000 progress at 100/tick takes exactly 50 ticks
        world.Run(49);
        Assert.Empty(world.Units);
        world.Step();
        Assert.Equal("light_tank", Assert.Single(world.Units).DefId);
    }

    [Fact]
    public void MultiProducerBonus_DoesNotAccelerateStructureTabs()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        world.SpawnBuildingDirect(1, "conyard", new Int2(15, 10));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 2));
        world.SpawnBuildingDirect(1, "barracks", new Int2(20, 10));

        // Even with 2 conyards, power_plant still takes 100 ticks and pillbox still takes 80 ticks
        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        world.EnqueueCommand(new QueueBuildCommand(1, "pillbox"));
        world.Run(79);
        Assert.False(world.GetPlayer(1).DefenseQueue.Active!.IsReady);
        world.Step();
        Assert.True(world.GetPlayer(1).DefenseQueue.Active!.IsReady);

        world.Run(19);
        Assert.False(world.GetPlayer(1).BuildingQueue.Active!.IsReady);
        world.Step();
        Assert.True(world.GetPlayer(1).BuildingQueue.Active!.IsReady);
    }

    [Theory]
    [InlineData("\"extraProducerSpeedBonusPct\": 25", "\"extraProducerSpeedBonusPct\": -1", "extraProducerSpeedBonusPct")]
    [InlineData("\"extraProducerSpeedBonusPct\": 25", "\"extraProducerSpeedBonusPct\": 101", "extraProducerSpeedBonusPct")]
    [InlineData("\"maxProducerSpeedBonusPct\": 100", "\"maxProducerSpeedBonusPct\": -5", "maxProducerSpeedBonusPct")]
    public void RulesValidation_RejectsInvalidProducerSpeedBonusConfig(string oldText, string newText, string expected)
    {
        var ex = Assert.Throws<RulesValidationException>(() => TestRules.LoadWith(oldText, newText));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void MultiProducerBonus_DefaultsToZeroWhenOmittedFromRules()
    {
        var rules = TestRules.LoadWith(
            "\"buildRadiusTiles\": 6,\n    \"extraProducerSpeedBonusPct\": 25,\n    \"maxProducerSpeedBonusPct\": 100",
            "\"buildRadiusTiles\": 6");
        Assert.Equal(0, rules.Sim.ExtraProducerSpeedBonusPct);
        Assert.Equal(0, rules.Sim.MaxProducerSpeedBonusPct);
    }
}
