using Rts.Core.Math;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

public sealed class CombatVisionTests
{
    [Fact]
    public void AutoAcquisition_IgnoresEnemyInWeaponRangeWhenBlockedByOpaqueTerrain()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 11, mapWidth: 24, mapHeight: 24, 1, 2);

        // Opaque wall at x = 10 separating two tanks that are within weapon range (4 tiles < 5 tile range).
        for (int y = 0; y < 24; y++)
        {
            world.Map.SetTerrainOpaque(new Int2(10, y), true);
            world.Map.SetTerrainBlocked(new Int2(10, y), true);
        }

        var p1Tank = world.SpawnUnitDirect(1, "light_tank", new Int2(8, 12));
        var p2Tank = world.SpawnUnitDirect(2, "light_tank", new Int2(12, 12));

        for (int i = 0; i < 40; i++) world.Step();

        Assert.Equal(p1Tank.MaxHp, p1Tank.Hp);
        Assert.Equal(p2Tank.MaxHp, p2Tank.Hp);

        // Open a sightline through (10, 12) -> both tanks spot each other and immediately exchange fire.
        world.Map.SetTerrainOpaque(new Int2(10, 12), false);
        p1Tank.PreAim(p2Tank.Pos);
        world.Step();

        Assert.True(p1Tank.Hp < p1Tank.MaxHp || p2Tank.Hp < p2Tank.MaxHp);
    }

    [Fact]
    public void Turret_DoesNotFireAtUnseenEnemy_FiresWhenSpottedByFriendlyScout()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 12, mapWidth: 24, mapHeight: 24, 1, 2);

        for (int y = 0; y < 24; y++)
        {
            world.Map.SetTerrainOpaque(new Int2(10, y), true);
            world.Map.SetTerrainBlocked(new Int2(10, y), true);
        }

        world.SpawnBuildingDirect(1, "conyard", new Int2(1, 1));
        var pillbox = world.SpawnBuildingDirect(1, "pillbox", new Int2(8, 12)); // range 5, no power needed
        var enemy = world.SpawnUnitDirect(2, "infantry", new Int2(12, 12)); // dist 4 <= 5, hidden behind opaque wall

        for (int i = 0; i < 20; i++) world.Step();
        Assert.Equal(enemy.MaxHp, enemy.Hp);
        Assert.Null(pillbox.TargetEntityId);

        // Friendly scout behind the wall grants Player 1 vision of the enemy -> turret fires over the wall!
        world.SpawnUnitDirect(1, "harvester", new Int2(14, 12));
        world.Step();

        Assert.Equal(enemy.Id, pillbox.TargetEntityId);
        Assert.True(enemy.Hp < enemy.MaxHp);
    }

    [Fact]
    public void IssueAttackCommand_RejectsHiddenUnitAndUnseenBuilding()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 13, mapWidth: 40, mapHeight: 40, 1, 2);

        var attacker = world.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        var hiddenUnit = world.SpawnUnitDirect(2, "harvester", new Int2(30, 30));
        var hiddenBuilding = world.SpawnBuildingDirect(2, "power_plant", new Int2(32, 32));

        world.EnqueueCommand(new AttackTargetCommand(1, [attacker.Id], hiddenUnit.Id));
        world.Step();
        Assert.Null(attacker.Combat!.TargetEntityId);
        Assert.False(attacker.HasPath);

        world.EnqueueCommand(new AttackTargetCommand(1, [attacker.Id], hiddenBuilding.Id));
        world.Step();
        Assert.Null(attacker.Combat.TargetEntityId);
        Assert.False(attacker.HasPath);
    }

    [Fact]
    public void ExplicitUnitTarget_ChasesToLastKnownTile_AndDropsCleanlyIfTargetEscapes()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 14, mapWidth: 48, mapHeight: 24, 1, 2);

        // Infantry (speed 60, sight 6, range 4) targets Light Tank (speed 110) at distance 6 (visible, out of range).
        var chaser = world.SpawnUnitDirect(1, "infantry", new Int2(10, 12));
        var runner = world.SpawnUnitDirect(2, "light_tank", new Int2(16, 12));

        world.EnqueueCommand(new AttackTargetCommand(1, [chaser.Id], runner.Id));
        world.EnqueueCommand(new MoveUnitsCommand(2, [runner.Id], new Int2(42, 12)));
        world.Step();

        Assert.Equal(runner.Id, chaser.Combat!.TargetEntityId);
        Assert.Equal(new Int2(16, 12), chaser.Combat.LastKnownTargetTile);

        // Run until runner escapes into fog and chaser reaches LastKnownTargetTile.
        bool sawFogPursuit = false;
        for (int i = 0; i < 400; i++)
        {
            world.Step();
            if (chaser.Combat.IsPursuingLastKnownTile)
            {
                sawFogPursuit = true;
            }
            if (sawFogPursuit && chaser.Combat.TargetEntityId is null)
            {
                break;
            }
        }

        Assert.True(sawFogPursuit, "Attacker should pursue the last known tile after losing sight.");
        Assert.Null(chaser.Combat.TargetEntityId);
        Assert.Null(chaser.Combat.LastKnownTargetTile);
        Assert.False(chaser.Combat.IsPursuingLastKnownTile);
        Assert.False(chaser.HasPath);
        Assert.True(chaser.Pos.ToTile(rules.Sim.MilliPerTile).X >= 16);
    }

    [Fact]
    public void ExplicitUnitTarget_ChasesToLastKnownTile_AndReEngagesWhenSpottedAgain()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 15, mapWidth: 40, mapHeight: 24, 1, 2);

        var chaser = world.SpawnUnitDirect(1, "light_tank", new Int2(10, 12)); // sight 7, speed 110
        var target = world.SpawnUnitDirect(2, "harvester", new Int2(17, 12));  // dist 7 -> visible

        world.EnqueueCommand(new AttackTargetCommand(1, [chaser.Id], target.Id));
        world.Step();
        Assert.Equal(target.Id, chaser.Combat!.TargetEntityId);

        // Move target just past sight edge (2 tiles further east) and stop it there -> chaser loses sight briefly,
        // pursues LastKnownTargetTile, re-spots target, and destroys it.
        target.Pos = MilliPos.FromTileCenter(new Int2(19, 12), rules.Sim.MilliPerTile);
        world.Step();
        Assert.True(chaser.Combat.IsPursuingLastKnownTile);

        for (int i = 0; i < 800 && !target.IsDestroyed; i++)
        {
            world.Step();
        }

        Assert.Null(world.GetUnit(target.Id));
    }

    [Fact]
    public void ExplicitAttack_OnRememberedFoggedBuildingDestroyedInFog_MarchesAndDropsWhenScoutedEmpty()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 16, mapWidth: 48, mapHeight: 24, 1, 2);

        world.SpawnBuildingDirect(1, "conyard", new Int2(2, 2));
        world.SpawnBuildingDirect(2, "conyard", new Int2(42, 2));
        var enemyPlant = world.SpawnBuildingDirect(2, "power_plant", new Int2(25, 12));
        var scout = world.SpawnUnitDirect(1, "infantry", new Int2(21, 12)); // sees enemyPlant
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(8, 12)); // far away

        // Discover enemyPlant, then retreat scout into fog.
        world.Step();
        scout.Pos = MilliPos.FromTileCenter(new Int2(2, 12), rules.Sim.MilliPerTile);
        world.Step();

        // Sell enemyPlant while unseen -> P1 still remembers it in fog.
        world.EnqueueCommand(new SellBuildingCommand(2, enemyPlant.Id));
        world.Step();
        Assert.Null(world.GetBuilding(enemyPlant.Id));
        Assert.True(world.GetVisibility(1).TryGetRememberedBuilding(enemyPlant.Id, out _));

        // Player 1 orders tank to attack the remembered ghost -> accepted without leaking destruction!
        world.EnqueueCommand(new AttackTargetCommand(1, [tank.Id], enemyPlant.Id));
        world.Step();
        Assert.Equal(enemyPlant.Id, tank.Combat!.TargetEntityId);
        Assert.True(tank.Combat.TargetIsBuilding);
        Assert.True(tank.HasPath);

        // Tank marches east until it scouts the empty tiles -> ghost evicted and target dropped cleanly.
        for (int i = 0; i < 400 && tank.Combat.TargetEntityId is not null; i++)
        {
            world.Step();
        }

        Assert.False(world.GetVisibility(1).TryGetRememberedBuilding(enemyPlant.Id, out _));
        Assert.Null(tank.Combat.TargetEntityId);
        Assert.Null(tank.Combat.LastKnownTargetTile);
        Assert.False(tank.Combat.TargetIsBuilding);
        Assert.False(tank.HasPath);
        Assert.True(tank.Pos.ToTile(rules.Sim.MilliPerTile).X >= 17);
    }

    [Fact]
    public void ChasingATargetThatDiesInFog_DoesNotStopEarly()
    {
        var world = new SimWorld(TestRules.Load());
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(20, 20));
        var target = world.SpawnUnitDirect(2, "harvester", new Int2(26, 20));
        world.EnqueueCommand(new AttackTargetCommand(1, [tank.Id], target.Id));
        world.Step();
        target.Teleport(new Int2(60, 60));
        world.Step();
        Assert.True(tank.Combat!.IsPursuingLastKnownTile);

        target.Damage(target.Hp);
        world.Run(3);
        Assert.True(tank.Combat.IsPursuingLastKnownTile, "Stopping would tell the owner that the hidden target died.");
    }
}
