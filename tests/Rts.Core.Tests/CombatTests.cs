using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

public sealed class CombatTests
{
    private static RulesDatabase LoadRules() =>
        RulesDatabase.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "rules.json"));

    [Fact]
    public void TwoOpposingLightTanks_InRange_ExchangeFireUntilOneIsDestroyed()
    {
        var rules = LoadRules();
        var world = new SimWorld(rules, seed: 20);

        // Place two Light Tanks 3 tiles apart (3000 milli < 5000 attackRangeMilli).
        var p1Tank = world.SpawnUnitDirect(1, "light_tank", new Int2(10, 10));
        var p2Tank = world.SpawnUnitDirect(2, "light_tank", new Int2(13, 10));

        // Both turrets swing a quarter turn and fire on the same ticks. P1 has the lower ID, so it shoots first, and its 7th
        // hit (7 * 44 >= 300) kills P2 before P2 can answer. P1 has then taken 6 hits.
        for (int i = 0; i < 400; i++)
        {
            world.Step();
            if (world.Units.Count < 2) break;
        }

        var survivor = Assert.Single(world.Units);
        Assert.Equal(p1Tank.Id, survivor.Id);
        Assert.Equal(1, survivor.OwnerId);
        Assert.Equal(300 - 6 * 44, survivor.Hp);
        Assert.Null(world.GetUnit(p2Tank.Id));
    }

    [Fact]
    public void MoveAndAttackCommands_ChaseOutOfRangeTargetAndDestroyIt()
    {
        var rules = LoadRules();
        var world = new SimWorld(rules, seed: 21);

        var p1Tank = world.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        var p2Tank = world.SpawnUnitDirect(2, "light_tank", new Int2(16, 5));

        // First move P1 tank to (10, 5) — target at (16, 5) is visible (dist 6 <= sight 7) but out of weapon range (5).
        world.EnqueueCommand(new MoveUnitsCommand(1, [p1Tank.Id], new Int2(10, 5)));
        for (int i = 0; i < 60; i++) world.Step();
        Assert.Equal(new Int2(10, 5), p1Tank.Pos.ToTile(rules.Sim.MilliPerTile));

        // Now issue AttackTargetCommand on visible out-of-range enemy tank at (16, 5)
        world.EnqueueCommand(new AttackTargetCommand(1, [p1Tank.Id], p2Tank.Id));
        for (int i = 0; i < 500; i++)
        {
            world.Step();
            if (world.Units.Count < 2) break;
        }

        var survivor = Assert.Single(world.Units);
        Assert.Equal(p1Tank.Id, survivor.Id);
        Assert.Null(world.GetUnit(p2Tank.Id));
    }

    [Fact]
    public void SimSnapshot_ReflectsBuildingsUnitsOreAndRecentAttacks()
    {
        var rules = LoadRules();
        var world = new SimWorld(rules, seed: 22);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var p1Tank = world.SpawnUnitDirect(1, "light_tank", new Int2(10, 10));
        var p2Tank = world.SpawnUnitDirect(2, "light_tank", new Int2(12, 10));
        world.Map.SetOre(new Int2(20, 20), 500);
        p1Tank.PreAim(p2Tank.Pos);
        p2Tank.PreAim(p1Tank.Pos);

        world.Step();
        var snap = world.CreateSnapshot();

        Assert.Equal(1, snap.CurrentTick);
        Assert.Single(snap.Buildings);
        Assert.Equal(2, snap.Units.Count);
        Assert.Single(snap.OreTiles);
        Assert.Equal(2, snap.RecentAttacks.Count);
        Assert.Contains(snap.RecentAttacks, a => a.AttackerId == p1Tank.Id);
        Assert.Equal(300 - 44, p2Tank.Hp);
    }
}
