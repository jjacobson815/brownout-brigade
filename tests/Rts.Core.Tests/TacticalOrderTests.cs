using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Xunit;

namespace Rts.Core.Tests;

public sealed class TacticalOrderTests
{
    [Fact]
    public void AttackMove_StopsToKillEnemyThenResumesToGoal()
    {
        var world = new SimWorld(TestRules.Load());
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        var enemy = world.SpawnUnitDirect(2, "harvester", new Int2(15, 5));
        world.SpawnBuildingDirect(2, "conyard", new Int2(50, 50));
        var goal = new Int2(25, 5);

        world.EnqueueCommand(new AttackMoveCommand(1, [tank.Id], goal));
        world.Run(150);

        // Halted at weapon range, still remembering the goal.
        Assert.NotNull(world.GetUnit(enemy.Id));
        Assert.True(enemy.Hp < enemy.MaxHp);
        Assert.False(tank.HasPath);
        Assert.Equal(goal, tank.Combat!.AttackMoveGoal);
        var heldAt = tank.Pos;
        world.Run(20);
        Assert.Equal(heldAt, tank.Pos);

        world.Run(1000);
        Assert.Null(world.GetUnit(enemy.Id));
        Assert.Equal(goal, tank.Pos.ToTile(1000));
        Assert.Null(tank.Combat.AttackMoveGoal);
    }

    [Fact]
    public void PlainMove_DoesNotStopForEnemies()
    {
        var world = new SimWorld(TestRules.Load());
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        world.SpawnUnitDirect(2, "harvester", new Int2(15, 8));

        world.EnqueueCommand(new MoveUnitsCommand(1, [tank.Id], new Int2(25, 5)));
        world.Run(200);

        Assert.Equal(new Int2(25, 5), tank.Pos.ToTile(1000));
    }

    [Fact]
    public void IdleUnit_EngagesBuildings_ArmedOnesFirst()
    {
        var world = new SimWorld(TestRules.Load());
        // The plant is nearer, but the pillbox is the threat.
        var plant = world.SpawnBuildingDirect(2, "power_plant", new Int2(12, 10));
        var pillbox = world.SpawnBuildingDirect(2, "pillbox", new Int2(14, 10));
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(10, 10));
        tank.PreAim(pillbox.NearestPointMilli(tank.Pos, world.Rules.Sim.MilliPerTile));

        world.Step();

        Assert.Equal(plant.MaxHp, plant.Hp);
        Assert.True(pillbox.Hp < pillbox.MaxHp);
    }

    [Fact]
    public void AttackMove_GroupSettles_AndAllOrdersEnd()
    {
        var world = new SimWorld(TestRules.Load());
        var ids = Enumerable.Range(0, 8)
            .Select(i => world.SpawnUnitDirect(1, "infantry", new Int2(5 + i % 4, 5 + i / 4)).Id)
            .ToArray();

        world.EnqueueCommand(new AttackMoveCommand(1, ids, new Int2(15, 15)));
        world.Run(500);

        Assert.All(world.Units, u =>
        {
            Assert.False(u.HasPath);
            Assert.Null(u.Combat!.AttackMoveGoal);
            Assert.True(u.Pos.ToTile(1000).ChebyshevDistance(new Int2(15, 15)) <= 3);
        });
    }

    [Fact]
    public void MoveAndAttackOrders_CancelAttackMove()
    {
        var world = new SimWorld(TestRules.Load());
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        var enemy = world.SpawnUnitDirect(2, "harvester", new Int2(11, 5));

        world.Execute(new AttackMoveCommand(1, [tank.Id], new Int2(20, 5)));
        Assert.NotNull(tank.Combat!.AttackMoveGoal);
        world.Execute(new MoveUnitsCommand(1, [tank.Id], new Int2(20, 5)));
        Assert.Null(tank.Combat.AttackMoveGoal);

        world.Execute(new AttackMoveCommand(1, [tank.Id], new Int2(20, 5)));
        world.Execute(new AttackTargetCommand(1, [tank.Id], enemy.Id));
        Assert.Null(tank.Combat.AttackMoveGoal);
        Assert.Equal(enemy.Id, tank.Combat.TargetEntityId);
    }

    [Fact]
    public void Stop_ClearsOrders_ButUnitStillDefendsItself()
    {
        var world = new SimWorld(TestRules.Load());
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(38, 5)); // spots far enemy so AttackTargetCommand is legal
        var far = world.SpawnUnitDirect(2, "harvester", new Int2(40, 5));

        world.EnqueueCommand(new AttackTargetCommand(1, [tank.Id], far.Id));
        world.Run(20);
        world.Execute(new StopCommand(1, [tank.Id]));
        var stoppedAt = tank.Pos;
        world.Run(40);

        Assert.Equal(stoppedAt, tank.Pos);
        Assert.Null(tank.Combat!.TargetEntityId);

        var near = world.SpawnUnitDirect(2, "harvester", new Int2(10, 5));
        world.Run(2);
        Assert.True(near.Hp < near.MaxHp);
    }

    [Fact]
    public void Stop_HaltsHarvesterUntilOrderedToMove()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "refinery", new Int2(10, 10));
        var harvester = Assert.Single(world.Units);
        world.Map.SetOre(new Int2(20, 10), 1000);
        world.Run(20);

        world.Execute(new StopCommand(1, [harvester.Id]));
        var stoppedAt = harvester.Pos;
        world.Run(100);
        Assert.Equal(stoppedAt, harvester.Pos);
        Assert.Equal(HarvesterFsmState.Idle, harvester.Harvester!.State);

        world.EnqueueCommand(new MoveUnitsCommand(1, [harvester.Id], new Int2(20, 10)));
        world.Run(600);
        Assert.True(harvester.Harvester.CompletedCycles >= 1);
    }

    [Fact]
    public void Orders_IgnoreUnitsOwnedByOtherPlayers()
    {
        var world = new SimWorld(TestRules.Load());
        var enemyTank = world.SpawnUnitDirect(2, "light_tank", new Int2(30, 30));
        world.Execute(new MoveUnitsCommand(2, [enemyTank.Id], new Int2(40, 30)));

        world.Execute(new StopCommand(1, [enemyTank.Id]));
        Assert.True(enemyTank.HasPath);
        world.Execute(new AttackMoveCommand(1, [enemyTank.Id], new Int2(5, 5)));
        Assert.Null(enemyTank.Combat!.AttackMoveGoal);
    }
}
