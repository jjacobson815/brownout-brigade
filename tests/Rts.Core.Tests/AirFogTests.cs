using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Xunit;

namespace Rts.Core.Tests;

public sealed class AirFogTests
{
    private static SimWorld WorldWithJet(out UnitEntity jet)
    {
        var world = new SimWorld(TestRules.Load(), seed: 3);
        world.SpawnBuildingDirect(1, "airfield", new Int2(5, 5));
        jet = world.SpawnJet();
        return world;
    }

    [Fact]
    public void FlyingJet_RevealsWhatItPasses_OverOpaqueTerrainToo()
    {
        var world = WorldWithJet(out var jet);
        for (int y = 0; y < 64; y++) world.Map.SetTerrainOpaque(new Int2(24, y), true);
        var grid = world.GetVisibility(1);
        Assert.False(grid.IsExplored(new Int2(30, 7)));

        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(40, 7)));
        world.RunUntil(() => jet.Pos.X >= 22_000);
        Assert.True(grid.IsVisible(new Int2(27, 7)));

        world.RunUntil(() => jet.Aircraft!.Phase == AircraftPhase.Parked);
        Assert.False(grid.IsVisible(new Int2(30, 7)));
        Assert.True(grid.IsExplored(new Int2(30, 7)));
    }

    [Fact]
    public void StrikeOnUnseenEnemy_IsRefused_ButUnseenGroundCanBeBombed()
    {
        var world = WorldWithJet(out var jet);
        var hidden = world.SpawnUnitDirect(2, "harvester", new Int2(50, 50));
        world.Execute(new AttackTargetCommand(1, [jet.Id], hidden.Id));
        Assert.Null(jet.Aircraft!.Strike);
        world.Execute(new AirStrikeCommand(1, [jet.Id], new Int2(50, 50)));
        Assert.NotNull(jet.Aircraft.Strike);
    }

    /// <summary>A target that slips into fog is bombed where it was last seen, whether it drove off or died there.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TargetLostInFog_LastSeenSpotIsBombed_AndItsFateStaysHidden(bool diesInFog)
    {
        var world = WorldWithJet(out var jet);
        var spotter = world.SpawnUnitDirect(1, "harvester", new Int2(46, 50));
        var target = world.SpawnUnitDirect(2, "harvester", new Int2(50, 50));
        MilliPos lastSeen = target.Pos;
        world.Execute(new AttackTargetCommand(1, [jet.Id], target.Id));
        world.Step();

        spotter.Teleport(new Int2(5, 60));
        target.Teleport(new Int2(60, 10));
        world.Step();
        if (diesInFog) target.Damage(target.Hp);
        world.Step();
        Assert.True(jet.Aircraft!.Strike!.Value.IsTargetLost);

        var impacts = new List<MilliPos>();
        world.RunUntil(() =>
        {
            impacts.AddRange(world.LastTickExplosions.Select(e => e.Pos));
            return impacts.Count == 4;
        });
        Assert.InRange(new MilliPos((impacts[1].X + impacts[2].X) / 2, (impacts[1].Y + impacts[2].Y) / 2).Distance(lastSeen), 0, 850);
    }

    [Fact]
    public void RememberedBuilding_DestroyedInFog_IsStillAttackedUntilTheJetSeesItGone()
    {
        var world = WorldWithJet(out var jet);
        var spotter = world.SpawnUnitDirect(1, "harvester", new Int2(46, 50));
        var plant = world.SpawnBuildingDirect(2, "power_plant", new Int2(50, 50));
        world.Step();
        spotter.Teleport(new Int2(5, 60));
        world.Step();
        plant.Damage(plant.Hp);
        world.Step();

        world.Execute(new AttackTargetCommand(1, [jet.Id], plant.Id));
        Assert.NotNull(jet.Aircraft!.Strike);
        world.Run(30);
        Assert.NotNull(jet.Aircraft.Strike);
        world.RunUntil(() => jet.Aircraft.Strike is null);
        Assert.Equal(4, jet.Aircraft.Ammo);
    }

    /// <summary>Two worlds that look the same to player 1 must keep looking the same, whatever hides in the fog.</summary>
    [Fact]
    public void PlayerView_IsIdentical_WhetherOrNotTheLostTargetDied()
    {
        List<string> Play(bool dies)
        {
            var world = WorldWithJet(out var jet);
            var spotter = world.SpawnUnitDirect(1, "harvester", new Int2(46, 50));
            var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(40, 50));
            var target = world.SpawnUnitDirect(2, "harvester", new Int2(50, 50));
            world.Step();
            world.EnqueueCommand(new AttackTargetCommand(1, [jet.Id, tank.Id], target.Id));
            world.Step();
            spotter.Teleport(new Int2(5, 60));
            target.Teleport(new Int2(62, 2));
            world.Step();
            if (dies) target.Damage(target.Hp);

            var frames = new List<string>();
            for (int i = 0; i < 300; i++)
            {
                world.Step();
                var view = world.CreateSnapshotForPlayer(1);
                frames.Add(string.Join("|", view.Units.Select(u => $"{u.Id}:{u.Pos}:{u.Heading}:{u.AimHeading}:{u.AltitudeMilli}")) +
                           $"#{view.Bombs.Count}#{view.RecentExplosions.Count}#{view.RecentDestructions.Count}#{view.RecentAttacks.Count}");
            }
            return frames;
        }

        Assert.Equal(Play(dies: false), Play(dies: true));
    }

    [Fact]
    public void Snapshot_ShowsEnemyJetAndBombsOnlyInSight_AndNeverItsOrdersOrAmmo()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(2, "airfield", new Int2(5, 5));
        var jet = world.SpawnJet(2);
        world.SpawnUnitDirect(1, "harvester", new Int2(40, 30));
        world.EnqueueCommand(new AirStrikeCommand(2, [jet.Id], new Int2(40, 30)));

        bool sawJet = false, sawBomb = false;
        for (int i = 0; i < 260; i++)
        {
            world.Step();
            var view = world.CreateSnapshotForPlayer(1);
            var grid = world.GetVisibility(1);
            var seen = view.Units.SingleOrDefault(u => u.Id == jet.Id);
            Assert.Equal(grid.IsAirspaceVisible(jet.Pos.ToTile(1000)), seen is not null);
            if (seen is not null)
            {
                sawJet = true;
                Assert.Null(seen.Aircraft);
                Assert.True(seen.AltitudeMilli > 0);
            }
            sawBomb |= view.Bombs.Count > 0;
            Assert.All(view.Bombs, b => Assert.True(grid.IsAirspaceVisible(b.Pos.ToTile(1000))));
            var enemy = view.Players.Single(p => p.PlayerId == 2);
            Assert.Equal(0, enemy.AircraftCount);
            Assert.Equal(0, enemy.AircraftPads);
            Assert.Null(enemy.AircraftQueue.ActiveDefId);
        }
        Assert.True(sawJet);
        Assert.True(sawBomb);
        Assert.NotNull(world.CreateSnapshotForPlayer(2).Units.Single(u => u.Id == jet.Id).Aircraft);
    }

    [Fact]
    public void ExplosionsAndLosses_InFog_AreNotReported()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnUnitDirect(1, "harvester", new Int2(5, 5));
        var victim = world.SpawnUnitDirect(2, "infantry", new Int2(50, 50));
        world.SpawnBuildingDirect(2, "airfield", new Int2(40, 55));
        var jet = world.SpawnJet(2);
        world.EnqueueCommand(new AirStrikeCommand(2, [jet.Id], new Int2(50, 50)));
        bool ownerSawLoss = false;
        for (int i = 0; i < 200; i++)
        {
            world.Step();
            var view = world.CreateSnapshotForPlayer(1);
            Assert.Empty(view.RecentExplosions);
            Assert.Empty(view.RecentDestructions);
            Assert.Empty(view.Bombs);
            ownerSawLoss |= world.CreateSnapshotForPlayer(2).RecentDestructions.Any(d => d.EntityId == victim.Id);
        }
        Assert.True(ownerSawLoss);
    }

    [Fact]
    public void AttackEvents_BlankOutWhoeverIsInFog()
    {
        var world = new SimWorld(TestRules.Load(), playerIds: [1, 2, 3]);
        world.SpawnBuildingDirect(2, "power_plant", new Int2(50, 30));
        // Flak reaches 8 tiles but the jet sees only 6, so the first shots come out of the fog.
        var flak = world.SpawnBuildingDirect(2, "flak_turret", new Int2(40, 30));
        var jet = world.SpawnUnitDirect(1, "bomber", new Int2(20, 30));
        world.SpawnUnitDirect(3, "harvester", new Int2(43, 30));
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(45, 30)));
        world.RunUntil(() => world.LastTickAttacks.Count > 0, 200);

        var real = world.LastTickAttacks.Single();
        Assert.Equal(flak.Id, real.AttackerId);
        var victimView = world.CreateSnapshotForPlayer(1).RecentAttacks.Single();
        Assert.True(victimView.IsFromHidden);
        Assert.Equal(0, victimView.AttackerId);
        Assert.Equal(0, victimView.AttackerOwnerId);
        Assert.Equal(real.ToPos, victimView.FromPos);
        Assert.Equal(real, world.CreateSnapshotForPlayer(2).RecentAttacks.Single());

        // The other way round, for a third player: the shooter is in sight but its victim is not.
        var bystanderView = world.CreateSnapshotForPlayer(3).RecentAttacks.Single();
        Assert.True(bystanderView.IsToHidden);
        Assert.Equal(flak.Id, bystanderView.AttackerId);
        Assert.Equal(bystanderView.FromPos, bystanderView.ToPos);
        Assert.Equal(0, bystanderView.Damage);
    }
}
