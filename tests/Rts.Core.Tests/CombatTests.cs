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

        // P1 tank has lower ID (1), so it acts first; however both fire on tick 0 because both start with 0 cooldown,
        // wait: if both fire on the same tick before destruction sweep, P1 kills P2 and P2 also hits P1 on the final volley,
        // OR if we give P1 tank two tanks or check that one is destroyed cleanly. Wait: two identical tanks firing simultaneously
        // will destroy EACH OTHER on the exact same tick (300 HP / 35 dmg = 9 shots -> tick 8*30 = 240).
        // Let's test both: give P1 a slight head start by issuing an AttackTargetCommand or test 1v1 + 2v1!
        // Actually wait: with 1v1 starting out of range where P1 moves in, or P1 fires 1 tick earlier, one survives;
        // let's make P2 tank slightly damaged or put 2 P1 tanks vs 1 P2 tank? Wait: prompt says:
        // "two opposing Light Tanks exchange fire until one is destroyed cleanly."
        // If P1 tank is spawned at (10,10) and P2 tank at (16,10) (6000 milli > 5000 range), and P1 gets AttackTargetCommand,
        // P1 moves into range first? No, once P1 enters 5000 milli, P2 auto-acquires on the same tick!
        // Wait: if P1 has reloadCooldown 0 and fires first, and we only want ONE destroyed cleanly:
        // Wait: in CombatSystem.StepCombat, P1 fires first and reduces P2 HP. On the killing blow (9th shot), P2 HP becomes 0 (IsDestroyed == true)!
        // Because CombatSystem checks `if (unit.IsDestroyed) continue;`, P2 is ALREADY dead on tick 240 when its turn in the loop comes!
        // So P1 SURVIVES with 20 HP (300 - 8*35 = 20 HP), and P2 is destroyed cleanly!
        for (int i = 0; i < 400; i++)
        {
            world.Step();
            if (world.Units.Count < 2) break;
        }

        var survivor = Assert.Single(world.Units);
        Assert.Equal(p1Tank.Id, survivor.Id);
        Assert.Equal(1, survivor.OwnerId);
        Assert.Equal(20, survivor.Hp);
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

        world.Step();
        var snap = world.CreateSnapshot();

        Assert.Equal(1, snap.CurrentTick);
        Assert.Single(snap.Buildings);
        Assert.Equal(2, snap.Units.Count);
        Assert.Single(snap.OreTiles);
        Assert.Equal(2, snap.RecentAttacks.Count);
        Assert.Contains(snap.RecentAttacks, a => a.AttackerId == p1Tank.Id);
        Assert.Equal(300 - 35, p2Tank.Hp);
    }
}
