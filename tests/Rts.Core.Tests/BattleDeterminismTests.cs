using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

public sealed class BattleDeterminismTests
{
    private const int BarracksId = 5;
    private const int PowerPlantId = 3;
    private const int PillboxId = 4;
    private const int GunTurretId = 6;

    [Fact]
    public void FullBattleWithEveryNewCommand_StaysInHashLockstepThroughMatchEnd()
    {
        var rules = TestRules.Load();
        var a = SetUpBattle(rules);
        var b = SetUpBattle(rules);

        for (int tick = 0; tick < 3000; tick++)
        {
            StepWithCommands(a, tick);
            StepWithCommands(b, tick);
            Assert.Equal(a.ComputeStateHash(), b.ComputeStateHash());
        }

        Assert.Equal(MatchPhase.Ended, a.Match.Phase);
        Assert.Equal(1, a.Match.WinnerPlayerId);
    }

    [Fact]
    public void StateHash_ChangesWithRallyPointPrimaryAndAttackMoveState()
    {
        AssertHashDiffers(new SetRallyPointCommand(1, BarracksId, new Int2(15, 15)), new SetRallyPointCommand(1, BarracksId, new Int2(16, 15)));
        AssertHashDiffers(new SetPrimaryBuildingCommand(1, BarracksId), new SetPrimaryBuildingCommand(1, PowerPlantId));
        AssertHashDiffers(new AttackMoveCommand(1, [7], new Int2(30, 14)), new MoveUnitsCommand(1, [7], new Int2(30, 14)));
    }

    private static void AssertHashDiffers(ISimCommand first, ISimCommand second)
    {
        var a = SetUpBattle(TestRules.Load());
        var b = SetUpBattle(TestRules.Load());
        a.Execute(first);
        b.Execute(second);
        Assert.NotEqual(a.ComputeStateHash(), b.ComputeStateHash());
    }

    private static SimWorld SetUpBattle(RulesDatabase rules)
    {
        var world = new SimWorld(rules, seed: 7);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        Assert.Equal(PowerPlantId, world.SpawnBuildingDirect(1, "power_plant", new Int2(10, 5)).Id);
        Assert.Equal(BarracksId, world.SpawnBuildingDirect(1, "barracks", new Int2(5, 10)).Id);
        world.SpawnBuildingDirect(2, "power_plant", new Int2(40, 40));
        Assert.Equal(PillboxId, world.SpawnBuildingDirect(2, "pillbox", new Int2(36, 38)).Id);
        Assert.Equal(GunTurretId, world.SpawnBuildingDirect(2, "gun_turret", new Int2(38, 36)).Id);
        for (int i = 0; i < 10; i++)
        {
            world.SpawnUnitDirect(1, i % 2 == 0 ? "light_tank" : "rocket_infantry", new Int2(14 + i % 5, 14 + i / 5));
        }
        return world;
    }

    private static void StepWithCommands(SimWorld world, int tick)
    {
        int[] army = world.Units.Where(u => u.OwnerId == 1).Select(u => u.Id).ToArray();
        ISimCommand[] commands = tick switch
        {
            1 =>
            [
                new SetRallyPointCommand(1, BarracksId, new Int2(15, 15)),
                new SetPrimaryBuildingCommand(1, BarracksId),
                new QueueBuildCommand(1, "infantry"),
                new QueueBuildCommand(1, "rocket_infantry")
            ],
            60 => [new StopCommand(1, army)],
            10 or 80 or 900 => [new AttackMoveCommand(1, army, new Int2(39, 39))],
            400 =>
            [
                new RepairBuildingCommand(2, PillboxId),
                new RepairBuildingCommand(2, GunTurretId),
                new SellBuildingCommand(1, PowerPlantId)
            ],
            _ => []
        };

        foreach (var command in commands)
        {
            world.EnqueueCommand(command);
        }
        world.Step();
    }
}
