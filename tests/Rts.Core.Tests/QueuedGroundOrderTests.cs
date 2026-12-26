using Rts.Core.Math;
using Rts.Core.Replay;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Xunit;

namespace Rts.Core.Tests;

public sealed class QueuedGroundOrderTests
{
    private static IReadOnlyList<QueuedGroundOrderSnapshot> Pending(SimWorld world, UnitEntity unit) =>
        world.CreateSnapshot().Units.Single(u => u.Id == unit.Id).QueuedOrders ?? [];

    [Fact]
    public void MoveLine_ExecutesInOrder_AndClearsWhenComplete()
    {
        var w = new SimWorld(TestRules.Load());
        var a = w.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [a.Id], new Int2(10, 5)));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [a.Id], new Int2(10, 12)));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [a.Id], new Int2(5, 12)));
        w.Step();
        Assert.Equal(new Int2(10, 5), a.PathGoalTile);
        Assert.Equal(new Int2?[] { new(10, 12), new(5, 12) }, Pending(w, a).Select(x => x.TargetTile));
        w.RunUntil(() => a.PathGoalTile == new Int2(10, 12));
        Assert.Equal(new Int2(10, 5), a.Pos.ToTile(1000));
        w.RunUntil(() => a.PathGoalTile == new Int2(5, 12));
        Assert.Equal(new Int2(10, 12), a.Pos.ToTile(1000));
        w.RunUntil(() => !a.HasPath);
        Assert.Equal(new Int2(5, 12), a.Pos.ToTile(1000));
        Assert.Empty(Pending(w, a));
    }

    [Fact]
    public void LineKeepsFirst32PerUnitAndAdmitsNewOrderAfterSpaceOpens()
    {
        var w = new SimWorld(TestRules.Load());
        var a = w.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        var b = w.SpawnUnitDirect(1, "light_tank", new Int2(5, 8));
        w.EnqueueCommand(new MoveUnitsCommand(1, [a.Id, b.Id], new Int2(8, 5)));
        for (int i = 0; i < 32; i++)
            w.EnqueueCommand(new QueueMoveUnitsCommand(1, [a.Id], new Int2(10, 10 + i)));
        var extra = new Int2(40, 40);
        w.EnqueueCommand(new QueueAttackMoveCommand(1, [a.Id, b.Id], extra));
        w.Step();
        Assert.Equal(32, Pending(w, a).Count);
        Assert.Equal(Enumerable.Range(0, 32).Select(i => (Int2?)new Int2(10, 10 + i)), Pending(w, a).Select(x => x.TargetTile));
        Assert.Equal(extra, Assert.Single(Pending(w, b)).TargetTile);
        w.RunUntil(() => Pending(w, a).Count < 32);
        Assert.Equal(31, Pending(w, a).Count);
        w.Execute(new QueueMoveUnitsCommand(1, [a.Id], extra));
        Assert.Equal(32, Pending(w, a).Count);
        Assert.Equal(extra, Pending(w, a)[^1].TargetTile);
        w.Execute(new StopCommand(1, [a.Id]));
        Assert.Empty(Pending(w, a));
    }

    [Fact]
    public void QueueBehindOrdinaryMove_ThenAttack_ThenAnotherMove()
    {
        var w = new SimWorld(TestRules.Load());
        w.SpawnBuildingDirect(2, "conyard", new Int2(50, 50));
        var a = w.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        var enemy = w.SpawnUnitDirect(2, "harvester", new Int2(10, 5));
        w.EnqueueCommand(new MoveUnitsCommand(1, [a.Id], new Int2(7, 5)));
        w.EnqueueCommand(new QueueAttackTargetCommand(1, [a.Id], enemy.Id));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [a.Id], new Int2(7, 15)));
        w.Step();
        Assert.Equal(new[] { GroundOrderKind.Attack, GroundOrderKind.Move }, Pending(w, a).Select(x => x.Kind));
        w.RunUntil(() => a.Combat!.TargetEntityId == enemy.Id);
        Assert.Equal(new Int2(7, 5), a.Pos.ToTile(1000));
        Assert.Single(Pending(w, a));
        w.RunUntil(() => a.PathGoalTile == new Int2(7, 15));
        Assert.Null(w.GetUnit(enemy.Id));
        w.RunUntil(() => !a.HasPath);
        Assert.Equal(new Int2(7, 15), a.Pos.ToTile(1000));
    }

    [Fact]
    public void AttackMove_WaitsThroughFightAndResumeBeforeFollowingOrder()
    {
        var w = new SimWorld(TestRules.Load());
        var a = w.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        var enemy = w.SpawnUnitDirect(2, "harvester", new Int2(15, 5));
        w.SpawnBuildingDirect(2, "conyard", new Int2(50, 50));
        w.EnqueueCommand(new QueueAttackMoveCommand(1, [a.Id], new Int2(25, 5)));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [a.Id], new Int2(25, 15)));
        w.Step();
        w.RunUntil(() => a.Combat!.IsAttackMovePaused && !a.HasPath);
        Assert.Single(Pending(w, a));
        Assert.NotNull(w.GetUnit(enemy.Id));
        w.RunUntil(() => a.PathGoalTile == new Int2(25, 15));
        Assert.Null(w.GetUnit(enemy.Id));
        Assert.Null(a.Combat!.AttackMoveGoal);
        Assert.Equal(new Int2(25, 5), a.Pos.ToTile(1000));
    }

    [Theory]
    [InlineData("move")]
    [InlineData("attack_move")]
    [InlineData("attack")]
    [InlineData("stop")]
    public void NonShiftOrderClearsOnlyOwnedSelectedUnits(string replacement)
    {
        var w = new SimWorld(TestRules.Load());
        var a = w.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        var b = w.SpawnUnitDirect(1, "light_tank", new Int2(5, 8));
        var enemy = w.SpawnUnitDirect(2, "harvester", new Int2(10, 5));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [a.Id, b.Id], new Int2(20, 5)));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [a.Id, b.Id], new Int2(20, 10)));
        w.Step();
        ISimCommand cmd = replacement switch
        {
            "move" => new MoveUnitsCommand(1, [a.Id], new Int2(5, 15)),
            "attack_move" => new AttackMoveCommand(1, [a.Id], new Int2(9, 15)),
            "attack" => new AttackTargetCommand(1, [a.Id], enemy.Id),
            _ => new StopCommand(1, [a.Id])
        };
        w.Execute(cmd);
        Assert.Empty(Pending(w, a));
        Assert.Single(Pending(w, b));
    }

    [Fact]
    public void SameTickReplacementClearsEarlierQueueBeforeDispatch()
    {
        var w = new SimWorld(TestRules.Load());
        var a = w.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [a.Id], new Int2(20, 5)));
        w.EnqueueCommand(new StopCommand(1, [a.Id]));
        w.Step();
        Assert.Empty(Pending(w, a));
        Assert.False(a.HasPath);
    }

    [Fact]
    public void GroupReadyTogetherUsesSharedFlow_AndLaterReadyUnitDoesNotWaitForOthers()
    {
        var w = new SimWorld(TestRules.Load());
        var a = w.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        var b = w.SpawnUnitDirect(1, "light_tank", new Int2(5, 8));
        var c = w.SpawnUnitDirect(1, "light_tank", new Int2(5, 12));
        w.EnqueueCommand(new MoveUnitsCommand(1, [c.Id], new Int2(5, 30)));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [c.Id, b.Id, a.Id, a.Id], new Int2(20, 8)));
        w.Step();
        Assert.Equal(new Int2(20, 8), a.FlowGoalTile);
        Assert.Equal(a.FlowGoalTile, b.FlowGoalTile);
        Assert.Equal(new Int2(5, 30), c.PathGoalTile);
        Assert.Single(Pending(w, c));
        w.RunUntil(() => c.PathGoalTile == new Int2(20, 8));
        Assert.Null(c.FlowGoalTile);
        Assert.Empty(Pending(w, c));
    }

    [Fact]
    public void EnemyAircraftAndInvalidTargetsIgnored_AndQueueRedactedForEnemy()
    {
        var w = new SimWorld(TestRules.Load());
        var a = w.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        var b = w.SpawnUnitDirect(2, "light_tank", new Int2(10, 5));
        var hidden = w.SpawnUnitDirect(2, "harvester", new Int2(40, 40));
        var jet = w.SpawnJet();
        w.EnqueueCommand(new MoveUnitsCommand(1, [a.Id], new Int2(8, 5)));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [a.Id, b.Id, jet.Id], new Int2(15, 5)));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [a.Id], new Int2(-1, 5)));
        w.EnqueueCommand(new QueueAttackTargetCommand(1, [a.Id, jet.Id], hidden.Id));
        w.EnqueueCommand(new QueueAttackTargetCommand(1, [a.Id], a.Id));
        w.Step();
        Assert.Single(Pending(w, a));
        Assert.Empty(Pending(w, b));
        Assert.Empty(Pending(w, jet));
        Assert.Null(jet.Aircraft!.Strike);
        Assert.Single(w.CreateSnapshotForPlayer(1).Units.Single(u => u.Id == a.Id).QueuedOrders!);
        var redacted = w.CreateSnapshotForPlayer(2).Units.Single(u => u.Id == a.Id);
        Assert.Null(redacted.QueuedOrders);
        Assert.Null(redacted.QueuedLineActiveMoveGoal);
        Assert.Equal(new Int2(8, 5), w.CreateSnapshotForPlayer(1).Units.Single(u => u.Id == a.Id).QueuedLineActiveMoveGoal);
    }

    [Fact]
    public void QueuedTargetThatLeavesVisionBeforeDispatchIsSkipped()
    {
        var w = new SimWorld(TestRules.Load());
        var attacker = w.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        var enemy = w.SpawnUnitDirect(2, "harvester", new Int2(10, 5));
        w.EnqueueCommand(new MoveUnitsCommand(1, [attacker.Id], new Int2(5, 15)));
        w.EnqueueCommand(new QueueAttackTargetCommand(1, [attacker.Id], enemy.Id));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [attacker.Id], new Int2(5, 20)));
        w.Step();
        Assert.Equal(2, Pending(w, attacker).Count);
        w.Execute(new MoveUnitsCommand(2, [enemy.Id], new Int2(40, 40)));
        w.RunUntil(() => attacker.PathGoalTile == new Int2(5, 20));
        Assert.Null(attacker.Combat!.TargetEntityId);
        Assert.Empty(Pending(w, attacker));
    }

    [Fact]
    public void RememberedBuildingSoldInFogDoesNotLeakThroughQueue()
    {
        var w = new SimWorld(TestRules.Load(), seed: 16, mapWidth: 48, mapHeight: 24);
        w.SpawnBuildingDirect(1, "conyard", new Int2(2, 2));
        w.SpawnBuildingDirect(2, "conyard", new Int2(42, 2));
        var plant = w.SpawnBuildingDirect(2, "power_plant", new Int2(25, 12));
        var scout = w.SpawnUnitDirect(1, "infantry", new Int2(21, 12));
        var tank = w.SpawnUnitDirect(1, "light_tank", new Int2(8, 12));
        w.Step();
        scout.Teleport(new Int2(2, 12));
        w.Step();
        w.Execute(new SellBuildingCommand(2, plant.Id));
        Assert.Null(w.GetBuilding(plant.Id));
        Assert.True(w.GetVisibility(1).TryGetRememberedBuilding(plant.Id, out _));
        w.EnqueueCommand(new MoveUnitsCommand(1, [tank.Id], new Int2(10, 12)));
        w.EnqueueCommand(new QueueAttackTargetCommand(1, [tank.Id], plant.Id));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [tank.Id], new Int2(10, 18)));
        w.Step();
        Assert.Equal(2, Pending(w, tank).Count);
        w.RunUntil(() => tank.Combat!.TargetEntityId == plant.Id);
        Assert.True(tank.Combat!.IsPursuingLastKnownTile);
        Assert.True(w.GetVisibility(1).TryGetRememberedBuilding(plant.Id, out _));
        w.RunUntil(() => tank.PathGoalTile == new Int2(10, 18));
        Assert.False(w.GetVisibility(1).TryGetRememberedBuilding(plant.Id, out _));
        Assert.Null(tank.Combat.TargetEntityId);
    }

    [Fact]
    public void UnreachableExplicitAttackDoesNotBlockFollowingMove()
    {
        var w = new SimWorld(TestRules.Load(), mapWidth: 40, mapHeight: 40);
        // The other side is genuinely visible thanks to our friendly scout, but completely unreachable.
        for (int y = 0; y < 40; y++) w.Map.SetTerrainBlocked(new Int2(15, y), true);
        var a = w.SpawnUnitDirect(1, "light_tank", new Int2(7, 20));
        w.SpawnUnitDirect(1, "harvester", new Int2(19, 20));
        var enemy = w.SpawnUnitDirect(2, "harvester", new Int2(20, 20));
        w.EnqueueCommand(new QueueAttackTargetCommand(1, [a.Id], enemy.Id));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [a.Id], new Int2(7, 25)));
        w.Step();
        w.RunUntil(() => a.PathGoalTile == new Int2(7, 25));
        Assert.Null(a.Combat!.TargetEntityId);
        Assert.Empty(Pending(w, a));
        Assert.NotNull(w.GetUnit(enemy.Id));
    }

    [Fact]
    public void SnapshotCopiesQueueAndHarvesterExecutesGroundMoves()
    {
        var w = new SimWorld(TestRules.Load());
        var a = w.SpawnUnitDirect(1, "harvester", new Int2(5, 5));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [a.Id], new Int2(10, 5)));
        w.EnqueueCommand(new QueueMoveUnitsCommand(1, [a.Id], new Int2(15, 5)));
        w.Step();
        var frozen = Pending(w, a);
        Assert.Single(frozen);
        w.RunUntil(() => a.PathGoalTile == new Int2(15, 5));
        Assert.Single(frozen);
        Assert.Empty(Pending(w, a));
        w.RunUntil(() => !a.HasPath);
        Assert.Equal(new Int2(15, 5), a.Pos.ToTile(1000));
    }

    [Fact]
    public void PendingOrderIdentityAndSequenceAreHashed()
    {
        var w = new SimWorld(TestRules.Load());
        var a = w.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        w.Execute(new MoveUnitsCommand(1, [a.Id], new Int2(20, 5)));
        w.Execute(new QueueMoveUnitsCommand(1, [a.Id], new Int2(20, 20)));
        var original = a.PendingGroundOrders[0];
        ulong hash = w.ComputeStateHash();
        foreach (var changed in new[] { original with { Sequence = original.Sequence + 1 },
                                       original with { TargetTile = new Int2(21, 20) },
                                       original with { Kind = GroundOrderKind.AttackMove },
                                       original with { TargetEntityId = 4 } })
        {
            a.ClearGroundOrders();
            a.EnqueueGroundOrder(changed);
            Assert.NotEqual(hash, w.ComputeStateHash());
        }
        a.ClearGroundOrders();
        Assert.NotEqual(hash, w.ComputeStateHash());
        a.EnqueueGroundOrder(original);
        Assert.Equal(hash, w.ComputeStateHash());
    }

    [Fact]
    public void QueuedOrdersAreCanonicalAcrossPlayerArrivalOrder()
    {
        SimWorld Create(bool reverse)
        {
            var w = new SimWorld(TestRules.Load(), 23);
            var a = w.SpawnUnitDirect(1, "light_tank", new Int2(6, 6));
            var b = w.SpawnUnitDirect(2, "light_tank", new Int2(45, 45));
            void Enqueue(int owner, UnitEntity unit, Int2 tile)
            {
                w.EnqueueCommand(new QueueMoveUnitsCommand(owner, [unit.Id], tile));
                w.EnqueueCommand(new QueueAttackMoveCommand(owner, [unit.Id], new Int2(25, 25)));
            }
            if (reverse) { Enqueue(2, b, new Int2(40, 40)); Enqueue(1, a, new Int2(10, 10)); }
            else { Enqueue(1, a, new Int2(10, 10)); Enqueue(2, b, new Int2(40, 40)); }
            return w;
        }
        var first = Create(false);
        var second = Create(true);
        for (int tick = 0; tick < 400; tick++)
        {
            first.Step();
            second.Step();
            Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
        }
    }

    [Fact]
    public void ReplayVersion3_RecordsQueuesAndMatchesEveryTick()
    {
        var rules = TestRules.Load();
        SimWorld Create()
        {
            var w = new SimWorld(rules, 99);
            w.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
            w.SpawnUnitDirect(2, "harvester", new Int2(10, 5));
            w.SpawnBuildingDirect(2, "conyard", new Int2(50, 50));
            return w;
        }
        var world = Create();
        var id = world.Units[0].Id;
        var enemy = world.Units[1].Id;
        var recorder = ReplayRecorder.ForWorld(world, 99, "queue", checkpointIntervalTicks: 1);
        world.EnqueueCommand(new QueueMoveUnitsCommand(1, [id], new Int2(8, 5)));
        world.EnqueueCommand(new QueueAttackTargetCommand(1, [id], enemy));
        world.EnqueueCommand(new QueueAttackMoveCommand(1, [id], new Int2(20, 20)));
        for (int i = 0; i < 600; i++) recorder.CaptureAndStep(world);
        var replay = ReplayData.FromJson(recorder.Build(world).ToJson());
        Assert.Equal(3, replay.FormatVersion);
        Assert.IsType<QueueMoveUnitsCommand>(replay.TickCommands[0].Commands[0]);
        Assert.IsType<QueueAttackTargetCommand>(replay.TickCommands[0].Commands[1]);
        Assert.IsType<QueueAttackMoveCommand>(replay.TickCommands[0].Commands[2]);
        var result = new ReplayPlayer(replay, rules).PlayToEnd(Create());
        Assert.True(result.IsMatch);
        Assert.Equal(601, result.CheckpointsVerified);
        foreach (int version in new[] { 1, 2 })
        {
            Assert.Throws<ReplayValidationException>(() => (replay with { FormatVersion = version }).ToJson());
            Assert.Throws<ReplayValidationException>(() => ReplayData.FromJson(replay.ToJson().Replace("\"formatVersion\":3", $"\"formatVersion\":{version}")));
            Assert.Throws<ReplayValidationException>(() => new ReplayPlayer(replay with { FormatVersion = version }, rules));
        }
    }

    // Recorded with unmodified master c43d67c906f76c260497412e1409d0e5f774f593
    // before queue implementation. Rules are frozen alongside the original replay.
    [Fact]
    public void FrozenVersion2ReplayFromPreQueueMasterStillMatches()
    {
        string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var rules = RulesDatabase.LoadFromFile(Path.Combine(fixture, "replay-v2-d19-rules.json"));
        var replay = ReplayData.LoadFromFile(Path.Combine(fixture, "replay-v2-d19.json"));
        Assert.Equal(2, replay.FormatVersion);
        var w = new SimWorld(rules, 501, 48, 48, 1, 2);
        w.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        w.SpawnUnitDirect(2, "light_tank", new Int2(35, 35));
        var result = new ReplayPlayer(replay, rules).PlayToEnd(w);
        Assert.True(result.IsMatch);
        Assert.Equal(11, result.CheckpointsVerified);
    }
}
