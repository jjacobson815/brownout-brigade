using Rts.Core.Math;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

public sealed class TurretTraverseTests
{
    private static readonly Heading East = new(Heading.Scale, 0);

    [Fact]
    public void Turret_SwingsOntoTarget_BeforeFirstShot()
    {
        var world = new SimWorld(TestRules.Load());
        var tank = world.SpawnUnitDirect(1, "heavy_tank", new Int2(10, 10));
        var target = world.SpawnUnitDirect(2, "harvester", new Int2(14, 10));

        world.Step();
        Assert.NotEqual(Heading.South, tank.Combat!.AimHeading);
        Assert.NotEqual(East, tank.Combat.AimHeading);
        Assert.Equal(target.MaxHp, target.Hp);

        for (int i = 0; i < 20 && target.Hp == target.MaxHp; i++)
        {
            world.Step();
        }
        Assert.True(target.Hp < target.MaxHp);
        Assert.Equal(East, tank.Combat.AimHeading);
        Assert.Equal(Heading.South, tank.Heading); // the hull never moved
    }

    [Fact]
    public void Turret_TracksTarget_WhileHullDrivesElsewhere_ThenFacesForwardAgain()
    {
        var world = new SimWorld(TestRules.Load());
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(10, 10));
        var target = world.SpawnUnitDirect(2, "harvester", new Int2(14, 13));

        world.EnqueueCommand(new MoveUnitsCommand(1, [tank.Id], new Int2(10, 30)));
        world.Run(20);
        Assert.True(tank.HasPath);
        Assert.Equal(Heading.South, tank.Heading);
        Assert.Equal(Heading.Between(tank.PrevPos, target.Pos, Heading.South), tank.Combat!.AimHeading);
        Assert.True(target.Hp < target.MaxHp);

        world.Run(140);
        Assert.Equal(tank.Heading, tank.Combat.AimHeading);
    }

    [Fact]
    public void UnitWithoutTurret_AimsInstantly()
    {
        var world = new SimWorld(TestRules.Load());
        var rifle = world.SpawnUnitDirect(1, "infantry", new Int2(10, 10));
        var target = world.SpawnUnitDirect(2, "infantry", new Int2(13, 10));

        world.Step();

        Assert.Equal(East, rifle.Combat!.AimHeading);
        Assert.True(target.Hp < target.MaxHp);
    }

    [Fact]
    public void Snapshot_ShowsEnemyAim_WithoutRevealingItsTarget()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnUnitDirect(1, "harvester", new Int2(10, 10));
        var enemy = world.SpawnUnitDirect(2, "heavy_tank", new Int2(14, 10));
        world.Run(20);

        var seen = Assert.Single(world.CreateSnapshotForPlayer(1).Units, u => u.Id == enemy.Id);
        Assert.Equal(new Heading(-Heading.Scale, 0), seen.AimHeading);
        Assert.Null(seen.TargetEntityId);
    }

    [Fact]
    public void ArmedBuilding_PointsAtItsTarget()
    {
        var world = new SimWorld(TestRules.Load());
        var pillbox = world.SpawnBuildingDirect(1, "pillbox", new Int2(10, 10));
        world.SpawnUnitDirect(2, "infantry", new Int2(13, 10));

        world.Step();

        Assert.Equal(East, pillbox.AimHeading);
        Assert.Equal(East, world.CreateSnapshotForPlayer(2).Buildings.Single(b => b.Id == pillbox.Id).AimHeading);
    }

    [Fact]
    public void StateHash_IncludesHullAndTurretHeading()
    {
        var world = new SimWorld(TestRules.Load());
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(10, 10));
        ulong before = world.ComputeStateHash();

        tank.Combat!.AimHeading = East;
        ulong turned = world.ComputeStateHash();
        tank.Heading = East;

        Assert.NotEqual(before, turned);
        Assert.NotEqual(turned, world.ComputeStateHash());
    }

    /// <summary>Always swinging to whichever enemy is nearest would leave a slow turret going back and forth without firing.</summary>
    [Fact]
    public void Turret_StaysOnItsTarget_WhenEnemiesPassOnBothSides()
    {
        var world = new SimWorld(TestRules.Load());
        var tank = world.SpawnUnitDirect(1, "heavy_tank", new Int2(30, 30));
        for (int i = 0; i < 12; i++)
        {
            var miner = world.SpawnUnitDirect(2, "harvester", new Int2(i % 2 == 0 ? 28 : 32, 10 + i));
            world.EnqueueCommand(new MoveUnitsCommand(2, [miner.Id], new Int2(i % 2 == 0 ? 28 : 32, 60)));
        }
        world.RunUntil(() => world.LastTickAttacks.Count > 0);
        int shots = 0;
        for (int i = 0; i < 200; i++)
        {
            world.Step();
            shots += world.LastTickAttacks.Count(a => a.AttackerId == tank.Id);
        }
        Assert.InRange(shots, 4, 5); // one every 40 ticks
    }
}
