using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Xunit;

namespace Rts.Core.Tests;

public sealed class AirDeterminismTests
{
    /// <summary>Two players trade air strikes while tanks fight, bases burn and orders change mid-run.</summary>
    private static List<ulong> PlayBattle(out SimWorld world)
    {
        world = new SimWorld(TestRules.Load(), seed: 77);
        world.GetPlayer(1).Credits = 20_000;
        world.GetPlayer(2).Credits = 20_000;
        foreach (int player in new[] { 1, 2 })
        {
            int x = player == 1 ? 4 : 44;
            world.SpawnBuildingDirect(player, "conyard", new Int2(x, 10));
            for (int i = 0; i < 4; i++) world.SpawnBuildingDirect(player, "power_plant", new Int2(x + 3 * i, 5));
            world.SpawnBuildingDirect(player, "refinery", new Int2(x + 5, 10));
            world.SpawnBuildingDirect(player, "airfield", new Int2(x, 16));
            world.SpawnBuildingDirect(player, "flak_turret", new Int2(x + 8, 14));
            for (int i = 0; i < 3; i++) world.SpawnJet(player);
            for (int i = 0; i < 4; i++) world.SpawnUnitDirect(player, i % 2 == 0 ? "heavy_tank" : "rocket_infantry", new Int2(x + 2 * i, 24));
        }

        int[] Ids(SimWorld w, int player, bool jets) => w.Units
            .Where(u => u.OwnerId == player && u.Aircraft is not null == jets && u.Harvester is null)
            .Select(u => u.Id).ToArray();

        var rng = new SimRng(4242);
        var hashes = new List<ulong>();
        for (int tick = 0; tick < 1500; tick++)
        {
            if (tick % 90 == 0)
            {
                int player = 1 + tick / 90 % 2;
                world.EnqueueCommand(new AirStrikeCommand(player, Ids(world, player, true), new Int2(rng.NextInt(0, 64), rng.NextInt(0, 40))));
                world.EnqueueCommand(new AttackMoveCommand(player, Ids(world, player, false), new Int2(rng.NextInt(0, 64), rng.NextInt(0, 40))));
                world.EnqueueCommand(new QueueBuildCommand(player, "bomber"));
            }
            if (tick % 250 == 200) world.EnqueueCommand(new StopCommand(1, Ids(world, 1, true)));
            if (tick == 700 && world.Buildings.FirstOrDefault(b => b.OwnerId == 1 && b.Def.IsAirfield) is { } airfield)
            {
                world.EnqueueCommand(new SellBuildingCommand(1, airfield.Id));
            }
            world.Step();
            hashes.Add(world.ComputeStateHash());
        }
        return hashes;
    }

    [Fact]
    public void AirWar_ReplaysToTheSameHash_EveryTick()
    {
        var first = PlayBattle(out var world);
        Assert.Equal(first, PlayBattle(out _));
        Assert.Contains(world.Units, u => u.Aircraft is not null);
        Assert.Equal(first.Count, first.Distinct().Count());
    }

    [Fact]
    public void SnapshotsHaveNoSideEffects()
    {
        var a = new SimWorld(TestRules.Load());
        var b = new SimWorld(TestRules.Load());
        foreach (var world in new[] { a, b })
        {
            world.SpawnBuildingDirect(1, "airfield", new Int2(5, 5));
            var jet = world.SpawnJet();
            world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(30, 30)));
        }
        for (int i = 0; i < 200; i++)
        {
            a.Step();
            b.Step();
            b.CreateSnapshot();
            b.CreateSnapshotForPlayer(1);
            b.CreateSnapshotForPlayer(2);
            Assert.Equal(a.ComputeStateHash(), b.ComputeStateHash());
        }
    }

    public static TheoryData<string, Action<UnitEntity>> JetMutations => new()
    {
        { "Heading", j => j.Heading = j.Heading.Turn(50) },
        { "Phase", j => j.Aircraft!.Phase = AircraftPhase.Returning },
        { "Altitude", j => j.Aircraft!.AltitudeMilli++ },
        { "Speed", j => j.Aircraft!.SpeedMilli++ },
        { "HoverVelocity", j => j.Aircraft!.HoverVelocity = new MilliPos(1, 0) },
        { "Ammo", j => j.Aircraft!.Ammo-- },
        { "RearmTicks", j => j.Aircraft!.RearmTicks++ },
        { "LaunchDelayTicks", j => j.Aircraft!.LaunchDelayTicks++ },
        { "BombCooldownTicks", j => j.Aircraft!.BombCooldownTicks++ },
        { "HomeAirfieldId", j => j.Aircraft!.HomeAirfieldId = null },
        { "PadIndex", j => j.Aircraft!.PadIndex++ },
        { "HomePos", j => j.Aircraft!.HomePos += new MilliPos(1, 0) },
        { "HomelessTicks", j => j.Aircraft!.HomelessTicks++ },
        { "Strike", j => j.Aircraft!.Strike = null },
        { "StrikeTargetId", j => j.Aircraft!.Strike = j.Aircraft.Strike!.Value with { TargetId = 5 } },
        { "StrikeTargetIsBuilding", j => j.Aircraft!.Strike = j.Aircraft.Strike!.Value with { TargetIsBuilding = true } },
        { "StrikeTargetPos", j => j.Aircraft!.Strike = j.Aircraft.Strike!.Value with { TargetPos = MilliPos.Zero } },
        { "StrikeAim", j => j.Aircraft!.Strike = j.Aircraft.Strike!.Value with { Aim = MilliPos.Zero } },
        { "StrikeIsTargetLost", j => j.Aircraft!.Strike = j.Aircraft.Strike!.Value with { IsTargetLost = true } }
    };

    [Theory]
    [MemberData(nameof(JetMutations))]
    public void StateHash_CoversEveryPieceOfFlightState(string field, Action<UnitEntity> mutate)
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "airfield", new Int2(5, 5));
        var jet = world.SpawnJet();
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(30, 30)));
        world.Run(40);
        ulong before = world.ComputeStateHash();
        mutate(jet);
        Assert.True(before != world.ComputeStateHash(), $"{field} is missing from the state hash.");
    }

    [Fact]
    public void StateHash_CoversFallingBombs()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "airfield", new Int2(5, 5));
        var jet = world.SpawnJet();
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(30, 30)));
        world.RunUntil(() => world.Bombs.Count == 1);
        ulong before = world.ComputeStateHash();
        ((List<BombEntity>)world.Bombs).Clear();
        Assert.NotEqual(before, world.ComputeStateHash());
    }
}
