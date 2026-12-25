using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

public sealed class BarracksAndDefenseTests
{
    [Fact]
    public void Barracks_IsBuiltThroughProduction_ThenTrainsInfantry()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        var player = world.GetPlayer(1);

        world.Execute(new QueueBuildCommand(1, "barracks"));
        Assert.Null(player.BuildingQueue.Active); // needs a power plant
        world.Execute(new QueueBuildCommand(1, "infantry"));
        Assert.Null(player.InfantryQueue.Active); // needs a barracks

        world.SpawnBuildingDirect(1, "power_plant", new Int2(14, 10));
        world.EnqueueCommand(new QueueBuildCommand(1, "barracks"));
        world.Run(100);
        world.Execute(new PlaceBuildingCommand(1, "barracks", new Int2(10, 14)));

        int before = player.Credits;
        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        world.EnqueueCommand(new QueueBuildCommand(1, "rocket_infantry"));
        world.Run(50 + 70);

        Assert.Equal(["infantry", "rocket_infantry"], world.Units.Select(u => u.DefId));
        Assert.Equal(world.Rules.GetUnit("infantry").Cost + world.Rules.GetUnit("rocket_infantry").Cost, before - player.Credits);
    }

    [Fact]
    public void InfantryAndVehicles_TrainInParallel_AndCancelIndependently()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "power_plant", new Int2(5, 5));
        world.SpawnBuildingDirect(1, "barracks", new Int2(10, 10));
        world.SpawnBuildingDirect(1, "war_factory", new Int2(15, 10));
        var player = world.GetPlayer(1);

        world.EnqueueCommand(new QueueBuildCommand(1, "light_tank"));
        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        world.Run(10);
        Assert.Equal("light_tank", player.VehicleQueue.Active!.DefId);
        Assert.Equal("infantry", player.InfantryQueue.Active!.DefId);
        Assert.Equal("infantry", Assert.Single(player.InfantryQueue.QueuedDefIds));

        world.EnqueueCommand(new CancelBuildCommand(1, "infantry"));
        world.EnqueueCommand(new CancelBuildCommand(1, "infantry"));
        world.Run(90);
        Assert.Null(player.InfantryQueue.Active);
        Assert.Equal("light_tank", Assert.Single(world.Units).DefId);
        Assert.Equal(5000 - world.Rules.GetUnit("light_tank").Cost, player.Credits);
    }

    [Theory]
    [InlineData("infantry", "infantry", 15)]
    [InlineData("infantry", "light_tank", 6)]
    [InlineData("rocket_infantry", "light_tank", 48)]
    [InlineData("rocket_infantry", "infantry", 10)]
    [InlineData("light_tank", "infantry", 17)]
    public void Warheads_ScaleDamageByArmor(string attackerDef, string targetDef, int expectedDamage)
    {
        var world = new SimWorld(TestRules.Load());
        var attacker = world.SpawnUnitDirect(1, attackerDef, new Int2(10, 10));
        var target = world.SpawnUnitDirect(2, targetDef, new Int2(13, 10));
        attacker.PreAim(target.Pos);

        world.Step();

        Assert.Equal(expectedDamage, target.MaxHp - target.Hp);
        Assert.Equal(expectedDamage, world.LastTickAttacks.Single(a => a.AttackerId == attacker.Id).Damage);
    }

    [Fact]
    public void ComputeDamage_NeverRoundsToZero_UnlessImmune()
    {
        var warhead = new WarheadDef("w", new Dictionary<string, int> { ["tough"] = 1, ["immune"] = 0 });

        Assert.Equal(1, warhead.ComputeDamage(5, "tough"));
        Assert.Equal(0, warhead.ComputeDamage(5, "immune"));
        Assert.Equal(0, warhead.ComputeDamage(0, "tough"));
    }

    [Fact]
    public void ImmuneTargets_AreNeitherAcquiredNorAttackedOnOrder()
    {
        var rules = TestRules.LoadWith("\"infantry\": 100, \"light\": 40", "\"infantry\": 100, \"light\": 0");
        var world = new SimWorld(rules);
        var rifle = world.SpawnUnitDirect(1, "infantry", new Int2(10, 10));
        var tank = world.SpawnUnitDirect(2, "light_tank", new Int2(12, 10));

        world.Execute(new AttackTargetCommand(1, [rifle.Id], tank.Id));

        Assert.Null(rifle.Combat!.TargetEntityId);
        Assert.Equal(tank.MaxHp, tank.Hp);
    }

    [Fact]
    public void Turret_FiresAtEnemiesInRange_RespectingReload()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "power_plant", new Int2(5, 5));
        var turret = world.SpawnBuildingDirect(1, "gun_turret", new Int2(10, 10));
        var friendly = world.SpawnUnitDirect(1, "harvester", new Int2(12, 10));
        var inRange = world.SpawnUnitDirect(2, "harvester", new Int2(16, 10));
        var outOfRange = world.SpawnUnitDirect(2, "harvester", new Int2(25, 10));
        int shot = turret.Def.DamageAgainst("heavy");

        world.Step();
        Assert.Equal(inRange.Id, turret.TargetEntityId);
        Assert.Equal(shot, inRange.MaxHp - inRange.Hp);

        world.Run(turret.Def.ReloadTicks - 1);
        Assert.Equal(shot, inRange.MaxHp - inRange.Hp);
        world.Step();
        Assert.Equal(shot * 2, inRange.MaxHp - inRange.Hp);

        Assert.Equal(friendly.MaxHp, friendly.Hp);
        Assert.Equal(outOfRange.MaxHp, outOfRange.Hp);
    }

    [Fact]
    public void LowPower_DisablesPoweredTurret_ButNotPillbox_UntilRestored()
    {
        var world = new SimWorld(TestRules.Load());
        var turret = world.SpawnBuildingDirect(1, "gun_turret", new Int2(10, 10));
        var gunTarget = world.SpawnUnitDirect(2, "harvester", new Int2(15, 10));
        var pillbox = world.SpawnBuildingDirect(1, "pillbox", new Int2(10, 40));
        var pillTarget = world.SpawnUnitDirect(2, "harvester", new Int2(14, 40));
        Assert.True(world.GetPlayer(1).IsLowPower);

        world.Run(5);
        Assert.Equal(gunTarget.MaxHp, gunTarget.Hp);
        Assert.True(pillTarget.Hp < pillTarget.MaxHp);
        var snap = world.CreateSnapshot();
        Assert.False(snap.Buildings.Single(b => b.Id == turret.Id).IsWeaponOnline);
        Assert.True(snap.Buildings.Single(b => b.Id == pillbox.Id).IsWeaponOnline);

        world.SpawnBuildingDirect(1, "power_plant", new Int2(5, 5));
        world.Step();
        Assert.True(gunTarget.Hp < gunTarget.MaxHp);
        Assert.True(world.CreateSnapshot().Buildings.Single(b => b.Id == turret.Id).IsWeaponOnline);
    }

    [Theory]
    [InlineData("\"defeatCondition\": \"all_buildings\"", "\"defeatCondition\": \"coin_flip\"", "defeatCondition")]
    [InlineData("\"sellRefundPct\": 50", "\"sellRefundPct\": 101", "sellRefundPct")]
    [InlineData("\"repairHpPerTick\": 2", "\"repairHpPerTick\": 0", "repairHpPerTick")]
    [InlineData("\"armorType\": \"light\"", "\"armorType\": \"jelly\"", "jelly")]
    [InlineData("\"warhead\": \"rocket\"", "\"warhead\": \"laser\"", "laser")]
    [InlineData("\"infantry\": 25, \"light\": 120", "\"light\": 120", "missing a multiplier")]
    [InlineData("\"attackRangeMilli\": 6500", "\"attackRangeMilli\": 0", "attackRangeMilli")]
    [InlineData("\"category\": \"infantry\"", "\"category\": \"infantery\"", "infantery")]
    [InlineData("\"producesCategory\": \"infantry\"", "\"producesCategory\": \"infantery\"", "infantery")]
    public void InvalidRules_AreRejectedWithDescriptiveMessage(string oldText, string newText, string expected)
    {
        var ex = Assert.Throws<RulesValidationException>(() => TestRules.LoadWith(oldText, newText));
        Assert.Contains(expected, ex.Message);
    }
}
