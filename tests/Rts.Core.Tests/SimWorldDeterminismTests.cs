using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

public sealed class SimWorldDeterminismTests
{
    private static RulesDatabase LoadRules() =>
        RulesDatabase.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "rules.json"));

    [Fact]
    public void EntityIds_AreUnique_AndEachPlayersOwnSequenceIgnoresTheOthers()
    {
        var world = new SimWorld(LoadRules(), seed: 99);
        Assert.Equal([1, 3, 5], new[] { world.AllocateEntityId(1), world.AllocateEntityId(1), world.AllocateEntityId(1) });
        Assert.Equal([2, 4], new[] { world.AllocateEntityId(2), world.AllocateEntityId(2) });
        Assert.Equal(7, world.AllocateEntityId(1));
    }

    [Fact]
    public void TwoSimWorlds_SameSeedAndCommandStream_ProduceIdenticalStateHashesAfter500Ticks()
    {
        var rules = LoadRules();
        var worldA = new SimWorld(rules, seed: 12345);
        var worldB = new SimWorld(rules, seed: 12345);

        for (int tick = 0; tick < 500; tick++)
        {
            if (tick == 5)
            {
                var cmd = new QueueBuildCommand(1, "power_plant");
                worldA.EnqueueCommand(cmd);
                worldB.EnqueueCommand(cmd);
            }
            if (tick == 120)
            {
                var cmd = new PlaceBuildingCommand(1, "power_plant", new Int2(12, 12));
                worldA.EnqueueCommand(cmd);
                worldB.EnqueueCommand(cmd);
            }
            if (tick == 200)
            {
                var cmd = new MoveUnitsCommand(1, [1, 2], new Int2(20, 20));
                worldA.EnqueueCommand(cmd);
                worldB.EnqueueCommand(cmd);
            }

            worldA.Step();
            worldB.Step();

            Assert.Equal(worldA.CurrentTick, worldB.CurrentTick);
            Assert.Equal(worldA.ComputeStateHash(), worldB.ComputeStateHash());
        }

        Assert.Equal(500, worldA.CurrentTick);
    }
}
