using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Xunit;

namespace Rts.Core.Tests;

public sealed class AntiAirTests
{
    [Theory]
    [InlineData("infantry", false)]
    [InlineData("light_tank", false)]
    [InlineData("heavy_tank", false)]
    [InlineData("rocket_infantry", true)]
    public void OnlyRocketInfantry_ShootsAtFlyingJets(string shooterDef, bool canHit)
    {
        var world = new SimWorld(TestRules.Load());
        var shooter = world.SpawnUnitDirect(1, shooterDef, new Int2(20, 20));
        var jet = world.SpawnUnitDirect(2, "bomber", new Int2(20, 22));
        world.EnqueueCommand(new AttackTargetCommand(1, [shooter.Id], jet.Id));
        world.Run(20);
        Assert.Equal(canHit, jet.Hp < jet.MaxHp);
        if (!canHit) Assert.Null(shooter.Combat!.TargetEntityId);
    }

    [Theory]
    [InlineData("gun_turret", false)]
    [InlineData("pillbox", false)]
    [InlineData("flak_turret", true)]
    public void OnlyFlak_ShootsAtFlyingJets(string turretDef, bool canHit)
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "power_plant", new Int2(10, 10));
        world.SpawnBuildingDirect(1, turretDef, new Int2(20, 20));
        var jet = world.SpawnUnitDirect(2, "bomber", new Int2(20, 23));
        world.Run(10);
        Assert.Equal(canHit, jet.Hp < jet.MaxHp);
        if (canHit) Assert.Contains(world.LastTickAttacks.Concat(StepForAttack(world)), a => a.ToAltitudeMilli > 0 && a.WarheadId == "flak");
    }

    private static IEnumerable<AttackEventSnapshot> StepForAttack(SimWorld world)
    {
        for (int i = 0; i < 12; i++)
        {
            world.Step();
            foreach (var attack in world.LastTickAttacks) yield return attack;
        }
    }

    [Fact]
    public void Flak_IgnoresGroundUnits_AndNeedsPower()
    {
        var world = new SimWorld(TestRules.Load());
        var flak = world.SpawnBuildingDirect(1, "flak_turret", new Int2(20, 20));
        var tank = world.SpawnUnitDirect(2, "harvester", new Int2(20, 23));
        var jet = world.SpawnUnitDirect(2, "bomber", new Int2(22, 20));
        world.Run(20);
        Assert.Equal(jet.MaxHp, jet.Hp); // no power

        world.SpawnBuildingDirect(1, "power_plant", new Int2(10, 10));
        world.RunUntil(() => jet.Hp < jet.MaxHp, 200);
        Assert.Equal(tank.MaxHp, tank.Hp);
        Assert.NotEqual(tank.Id, flak.TargetEntityId);
    }

    [Fact]
    public void ParkedJet_IsAGroundTarget_UntilItTakesOff()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(2, "airfield", new Int2(20, 20));
        var jet = world.SpawnJet(2);
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(20, 24));
        world.EnqueueCommand(new AttackTargetCommand(1, [tank.Id], jet.Id));
        world.RunUntil(() => jet.Hp < jet.MaxHp, 60);

        world.EnqueueCommand(new AirStrikeCommand(2, [jet.Id], new Int2(50, 50)));
        world.Run(2);
        int hp = jet.Hp;
        world.Run(30);
        Assert.Equal(hp, jet.Hp);
        Assert.NotEqual(jet.Id, tank.Combat!.TargetEntityId);
    }

    [Fact]
    public void FlakBattery_ShootsDownALoneBomber_ButASingleGunLetsItThrough()
    {
        Assert.True(BombsDroppedAgainst(flakTurrets: 1) == 4);
        Assert.True(BombsDroppedAgainst(flakTurrets: 4) < 4);
    }

    private static int BombsDroppedAgainst(int flakTurrets)
    {
        var world = new SimWorld(TestRules.Load());
        for (int i = 0; i < 4; i++) world.SpawnBuildingDirect(2, "power_plant", new Int2(50, 40 + 3 * i));
        for (int i = 0; i < flakTurrets; i++) world.SpawnBuildingDirect(2, "flak_turret", new Int2(40, 28 + 2 * i));
        world.SpawnBuildingDirect(1, "airfield", new Int2(5, 5));
        var jet = world.SpawnJet();
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(42, 31)));
        int dropped = 0;
        for (int i = 0; i < 600 && world.GetUnit(jet.Id) is not null && jet.Aircraft!.Phase != AircraftPhase.Landing; i++)
        {
            world.Step();
            dropped += world.LastTickExplosions.Count;
        }
        return dropped;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void JetParkedOnAnyPad_CanBeReachedByGroundUnits(int pad)
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(2, "airfield", new Int2(30, 30));
        var jets = Enumerable.Range(0, 4).Select(_ => world.SpawnJet(2)).ToArray();
        world.SpawnUnitDirect(1, "harvester", new Int2(32, 34)).Harvester!.IsHalted = true; // spotter
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(15, 31));
        world.EnqueueCommand(new AttackTargetCommand(1, [tank.Id], jets[pad].Id));
        world.RunUntil(() => jets[pad].IsDestroyed, 600);
    }

    [Fact]
    public void RocketInfantry_WalkToTheShore_WhenAJetIsOverALake()
    {
        var world = new SimWorld(TestRules.Load());
        for (int y = 20; y < 50; y++) for (int x = 20; x < 50; x++) world.Map.SetTerrainBlocked(new Int2(x, y), true);
        var jet = world.SpawnUnitDirect(2, "bomber", new Int2(35, 35));
        world.SpawnUnitDirect(1, "bomber", new Int2(33, 35)); // spotter
        var soldier = world.SpawnUnitDirect(1, "rocket_infantry", new Int2(5, 35));
        world.Execute(new AttackTargetCommand(1, [soldier.Id], jet.Id));
        world.Run(60);
        Assert.True(soldier.Pos.X > 7000);
    }

    [Fact]
    public void UnreachableTarget_IsNotSearchedForEveryTick_ButIsReachedOnceTheWayOpens()
    {
        var world = new SimWorld(TestRules.Load());
        for (int y = 0; y < 64; y++) world.Map.SetTerrainBlocked(new Int2(20, y), true);
        var target = world.SpawnUnitDirect(2, "harvester", new Int2(24, 30));
        world.SpawnUnitDirect(1, "harvester", new Int2(26, 33)).Harvester!.IsHalted = true; // spotter
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(10, 30));
        world.Execute(new AttackTargetCommand(1, [tank.Id], target.Id));
        Assert.True(tank.Combat!.RepathDelayTicks > 0);
        world.Run(30);
        Assert.Equal(target.Id, tank.Combat.TargetEntityId);

        world.Map.SetTerrainBlocked(new Int2(20, 30), false);
        world.RunUntil(() => target.Hp < target.MaxHp, 300);
    }
}
