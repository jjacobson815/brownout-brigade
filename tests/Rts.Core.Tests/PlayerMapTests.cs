using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>
/// Orders, paths and harvesters must go by what the player has seen. Most tests play the same orders in two worlds that look
/// alike to player 1 and differ only in the fog.
/// </summary>
public sealed class PlayerMapTests
{
    private static SimWorld World(params int[] players) => new(TestRules.Load(), seed: 5, playerIds: players);

    private static List<string> Watch(SimWorld world, int ticks)
    {
        var frames = new List<string>();
        for (int i = 0; i < ticks; i++)
        {
            world.Step();
            var view = world.CreateSnapshotForPlayer(1);
            frames.Add(string.Join("|", view.Units.Select(u => $"{u.Id}{u.Pos}{u.AttackMoveGoal}{u.TargetEntityId}{u.HarvesterState}")) +
                       "#" + string.Join("|", view.OreTiles.Select(o => $"{o.Tile}{o.Amount}")) +
                       "#" + string.Join("|", view.Buildings.Select(b => b.Id)));
        }
        return frames;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void AttackMove_IntoTheUnknown_LooksTheSame_WhetherOrNotABuildingStandsThere(int tankCount)
    {
        List<string> Play(bool built)
        {
            var world = World();
            int[] tanks = Enumerable.Range(0, tankCount).Select(i => world.SpawnUnitDirect(1, "light_tank", new Int2(5 + i, 5)).Id).ToArray();
            if (built) world.SpawnBuildingDirect(2, "power_plant", new Int2(40, 5));
            world.EnqueueCommand(new AttackMoveCommand(1, tanks, new Int2(40, 5)));
            var frames = Watch(world, 150);
            Assert.Contains("(40, 5)", frames[^1]);
            return frames;
        }
        Assert.Equal(Play(built: false), Play(built: true));
    }

    [Fact]
    public void Tank_FindsItsWayAround_OnceItSeesAHiddenBuilding()
    {
        var world = World();
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(5, 20));
        for (int y = 16; y < 24; y += 2) world.SpawnBuildingDirect(2, "power_plant", new Int2(25, y));
        world.EnqueueCommand(new MoveUnitsCommand(1, [tank.Id], new Int2(45, 20)));
        world.RunUntil(() => tank.Pos.ToTile(1000) == new Int2(45, 20), 700);
    }

    [Fact]
    public void Path_GoesAroundARememberedBuilding_EvenIfItIsGone()
    {
        List<string> Play(bool destroyed)
        {
            var world = World();
            for (int y = 0; y < 64; y++) if (y is not (30 or 31) && y != 60) world.Map.SetTerrainBlocked(new Int2(30, y), true);
            var plug = world.SpawnBuildingDirect(2, "power_plant", new Int2(30, 30));
            var scout = world.SpawnUnitDirect(1, "light_tank", new Int2(26, 30));
            world.Step();
            scout.Teleport(new Int2(8, 30));
            world.Step();
            if (destroyed) plug.Damage(plug.Hp);
            world.Step();
            world.EnqueueCommand(new MoveUnitsCommand(1, [scout.Id], new Int2(50, 30)));
            return Watch(world, 100);
        }
        Assert.Equal(Play(destroyed: false), Play(destroyed: true));
    }

    [Fact]
    public void OreInFog_KeepsItsLastSeenAmount_UntilSeenAgain()
    {
        var world = World();
        var scout = world.SpawnUnitDirect(1, "light_tank", new Int2(20, 20));
        world.Map.SetOre(new Int2(22, 20), 800);
        world.Step();
        Assert.Equal(800, world.CreateSnapshotForPlayer(1).OreTiles.Single().Amount);

        scout.Teleport(new Int2(50, 50));
        world.Step();
        world.Map.ExtractOre(new Int2(22, 20), 300);
        world.Step();
        Assert.Equal(800, world.CreateSnapshotForPlayer(1).OreTiles.Single().Amount);
        Assert.Equal(500, world.CreateSnapshot().OreTiles.Single().Amount);

        world.SpawnBuildingDirect(2, "power_plant", new Int2(22, 20)); // covers the ore
        world.Step();
        Assert.Equal(800, world.CreateSnapshotForPlayer(1).OreTiles.Single().Amount);

        scout.Teleport(new Int2(20, 20));
        world.Step();
        Assert.Empty(world.CreateSnapshotForPlayer(1).OreTiles);
    }

    [Fact]
    public void Harvester_DoesNotReact_ToOreItsOwnerHasNotSeen()
    {
        List<string> Play(bool ore)
        {
            var world = World();
            var miner = world.SpawnUnitDirect(1, "harvester", new Int2(5, 5));
            if (ore) world.Map.SetOre(new Int2(40, 5), 1000);
            world.EnqueueCommand(new MoveUnitsCommand(1, [miner.Id], new Int2(40, 5)));
            return Watch(world, 300);
        }
        Assert.Equal(Play(ore: false), Play(ore: true));
    }

    [Fact]
    public void Harvester_SentToUnseenOre_MinesItOnArrival()
    {
        var world = World();
        var miner = world.SpawnUnitDirect(1, "harvester", new Int2(5, 5));
        world.Map.SetOre(new Int2(30, 5), 1000);
        world.Run(20);
        Assert.Equal(HarvesterFsmState.Idle, miner.Harvester!.State); // nothing known to mine yet
        world.EnqueueCommand(new MoveUnitsCommand(1, [miner.Id], new Int2(30, 5)));
        world.RunUntil(() => miner.Harvester.Cargo > 0, 500);
    }

    [Fact]
    public void Harvester_OnlyLearnsThatAFieldIsGone_WhenItIsInView()
    {
        var world = World();
        var miner = world.SpawnUnitDirect(1, "harvester", new Int2(5, 5));
        var scout = world.SpawnUnitDirect(1, "light_tank", new Int2(30, 8));
        world.Map.SetOre(new Int2(30, 5), 1000);
        world.Map.SetOre(new Int2(5, 40), 1000);
        world.SpawnUnitDirect(1, "infantry", new Int2(7, 40));
        world.Step();
        scout.Teleport(new Int2(50, 50));
        world.EnqueueCommand(new MoveUnitsCommand(1, [miner.Id], new Int2(30, 5)));
        world.Step();
        world.Map.ExtractOre(new Int2(30, 5), 1000);
        world.Run(60);
        Assert.Equal(new Int2(30, 5), miner.Harvester!.TargetOreTile);
        world.RunUntil(() => miner.Harvester.TargetOreTile == new Int2(5, 40), 400);
        Assert.InRange(miner.Pos.X, 23_000, 30_500);
    }

    [Fact]
    public void RallyPoint_IgnoresEnemiesOutOfSight()
    {
        MilliPos Play(bool ambush)
        {
            var world = new SimWorld(TestRules.LoadWith("\"buildTicks\": 50", "\"buildTicks\": 1"), seed: 5);
            world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
            world.SpawnBuildingDirect(1, "power_plant", new Int2(9, 5));
            var barracks = world.SpawnBuildingDirect(1, "barracks", new Int2(5, 9));
            if (ambush) world.SpawnUnitDirect(2, "harvester", new Int2(40, 9));
            world.EnqueueCommand(new SetRallyPointCommand(1, barracks.Id, new Int2(40, 9)));
            world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
            world.RunUntil(() => world.Units.Any(u => u.DefId == "infantry"));
            world.Run(60);
            var soldier = world.Units.Single(u => u.DefId == "infantry");
            Assert.Equal(new Int2(40, 9), soldier.PathGoalTile);
            return soldier.Pos;
        }
        Assert.Equal(Play(ambush: false), Play(ambush: true));
    }

    [Fact]
    public void BuildingSite_MustBeInView_SoARefusalRevealsNothing()
    {
        bool CanPlace(bool ambush, int x)
        {
            var world = new SimWorld(TestRules.LoadWith("\"buildTicks\": 160", "\"buildTicks\": 1"), seed: 5);
            world.GetPlayer(1).Credits = 50_000;
            world.SpawnBuildingDirect(1, "conyard", new Int2(20, 20));
            world.SpawnBuildingDirect(1, "power_plant", new Int2(20, 24));
            world.SpawnBuildingDirect(1, "refinery", new Int2(16, 20));
            if (ambush) world.SpawnUnitDirect(2, "infantry", new Int2(32, 21));
            world.EnqueueCommand(new QueueBuildCommand(1, "airfield"));
            world.Run(10);
            return world.CanPlaceBuilding(1, "airfield", new Int2(x, 20));
        }
        Assert.False(CanPlace(ambush: false, x: 28));
        Assert.False(CanPlace(ambush: true, x: 28));
        Assert.True(CanPlace(ambush: false, x: 24));
    }

    [Fact]
    public void OwnIds_DoNotCountWhatTheEnemyBuilds()
    {
        int NextId(int enemyUnits)
        {
            var world = World();
            for (int i = 0; i < enemyUnits; i++) world.SpawnUnitDirect(2, "infantry", new Int2(50, 40 + i));
            return world.SpawnUnitDirect(1, "infantry", new Int2(5, 5)).Id;
        }
        Assert.Equal(NextId(0), NextId(7));
    }

    [Fact]
    public void LossOfABuilding_IsReported_WhenOnlyItsNearEdgeIsInView()
    {
        var world = World();
        var airfield = world.SpawnBuildingDirect(2, "airfield", new Int2(26, 20));
        world.SpawnUnitDirect(1, "light_tank", new Int2(20, 21)); // sees 7 tiles, and the middle is 8 away
        world.Step();
        Assert.False(world.GetVisibility(1).IsVisible(airfield.CenterPos(1000).ToTile(1000)));
        airfield.Damage(airfield.Hp);
        world.Step();
        Assert.Equal(airfield.Id, world.CreateSnapshotForPlayer(1).RecentDestructions.Single().EntityId);
    }

    /// <summary>The target drives into fog and dies there on the very next tick.</summary>
    [Fact]
    public void Chase_CarriesOn_WhenTheTargetDiesJustInsideTheFog()
    {
        List<string> Play(bool dies)
        {
            var world = World();
            var soldier = world.SpawnUnitDirect(1, "infantry", new Int2(2, 10));
            world.SpawnUnitDirect(1, "harvester", new Int2(10, 10)).Harvester!.IsHalted = true; // spotter
            var miner = world.SpawnUnitDirect(2, "harvester", new Int2(15, 10));
            world.EnqueueCommand(new AttackTargetCommand(1, [soldier.Id], miner.Id));
            world.EnqueueCommand(new MoveUnitsCommand(2, [miner.Id], new Int2(40, 10)));
            world.RunUntil(() => world.CreateSnapshotForPlayer(1).Units.Count == 2, 300);
            if (dies) miner.Damage(miner.Hp);
            Assert.NotNull(soldier.Combat!.TargetEntityId);
            return Watch(world, 120);
        }
        Assert.Equal(Play(dies: false), Play(dies: true));
    }

    [Fact]
    public void AskingForASnapshot_WhileTheMapIsBeingSetUp_ChangesNothing()
    {
        ulong Play(Action<SimWorld> peek)
        {
            var world = World();
            var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(10, 10));
            var plant = world.SpawnBuildingDirect(2, "power_plant", new Int2(15, 10));
            peek(world);
            for (int y = 0; y < 30; y++) world.Map.SetTerrainOpaque(new Int2(13, y), true);
            world.EnqueueCommand(new AttackTargetCommand(1, [tank.Id], plant.Id));
            world.Run(100);
            Assert.Equal(plant.MaxHp, plant.Hp);
            return world.ComputeStateHash();
        }

        ulong untouched = Play(_ => { });
        Assert.Equal(untouched, Play(w => w.CreateSnapshotForPlayer(1)));
        Assert.Equal(untouched, Play(w => w.ComputeStateHash()));
        Assert.Equal(untouched, Play(w => w.GetVisibility(1)));
    }
}
