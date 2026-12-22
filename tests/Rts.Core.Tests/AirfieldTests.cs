using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

public sealed class AirfieldTests
{
    private const string OneTickBuilds = "\"buildTicks\": 1";

    /// <summary>Player 1 with everything a bomber needs and plenty of credits.</summary>
    private static SimWorld WorldWithAirfield(out BuildingEntity airfield, bool fastBuilds = true)
    {
        var rules = fastBuilds ? TestRules.LoadWith("\"buildTicks\": 180", OneTickBuilds) : TestRules.Load();
        var world = new SimWorld(rules);
        world.GetPlayer(1).Credits = 50_000;
        world.SpawnBuildingDirect(1, "conyard", new Int2(20, 20));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(24, 20));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(27, 20));
        airfield = world.SpawnBuildingDirect(1, "airfield", new Int2(20, 26));
        return world;
    }

    private static List<UnitEntity> Jets(SimWorld world) => world.Units.Where(u => u.Aircraft is not null).ToList();

    [Fact]
    public void Bomber_NeedsAnAirfield_AndAirfieldNeedsARefinery()
    {
        var world = new SimWorld(TestRules.Load());
        world.GetPlayer(1).Credits = 50_000;
        world.SpawnBuildingDirect(1, "conyard", new Int2(20, 20));

        world.EnqueueCommand(new QueueBuildCommand(1, "airfield"));
        world.EnqueueCommand(new QueueBuildCommand(1, "bomber"));
        world.Step();
        Assert.Null(world.GetPlayer(1).BuildingQueue.Active);
        Assert.Null(world.GetPlayer(1).AircraftQueue.Active);

        world.SpawnBuildingDirect(1, "power_plant", new Int2(24, 20));
        world.SpawnBuildingDirect(1, "refinery", new Int2(27, 20));
        world.Execute(new QueueBuildCommand(1, "airfield"));
        Assert.Equal("airfield", world.GetPlayer(1).BuildingQueue.Active!.DefId);
    }

    [Fact]
    public void Production_ParksEachJetOnItsOwnPad_AndStopsWhenPadsAreSpokenFor()
    {
        var world = WorldWithAirfield(out var airfield);
        for (int i = 0; i < 6; i++) world.EnqueueCommand(new QueueBuildCommand(1, "bomber"));
        world.Step();
        Assert.Equal(airfield.Def.Pads.Count, world.GetPlayer(1).AircraftQueue.Count + Jets(world).Count);

        world.Run(30);
        var jets = Jets(world);
        Assert.Equal(4, jets.Count);
        Assert.Equal([0, 1, 2, 3], jets.Select(j => j.Aircraft!.PadIndex).Order());
        Assert.Equal(4, jets.Select(j => j.Pos).Distinct().Count());
        Assert.All(jets, j => Assert.Equal(AircraftPhase.Parked, j.Aircraft!.Phase));

        world.Execute(new QueueBuildCommand(1, "bomber"));
        world.Run(5);
        Assert.Equal(4, Jets(world).Count);

        // A pad belongs to its jet even while the jet is away, and frees up only when the jet is lost.
        world.EnqueueCommand(new AirStrikeCommand(1, [jets[0].Id], new Int2(50, 50)));
        world.Run(40);
        world.Execute(new QueueBuildCommand(1, "bomber"));
        world.Run(5);
        Assert.Equal(4, Jets(world).Count);
        jets[0].Damage(jets[0].Hp);
        world.Step();
        world.Execute(new QueueBuildCommand(1, "bomber"));
        world.Run(5);
        Assert.Equal(4, Jets(world).Count);
        Assert.DoesNotContain(jets[0], Jets(world));
    }

    [Fact]
    public void FinishedJet_WaitsForAPad_WhenAnotherAirfieldWasLost()
    {
        var world = WorldWithAirfield(out _, fastBuilds: false);
        var second = world.SpawnBuildingDirect(1, "airfield", new Int2(27, 26));
        for (int i = 0; i < 4; i++) world.SpawnJet();
        world.EnqueueCommand(new QueueBuildCommand(1, "bomber"));
        world.Run(100);
        world.EnqueueCommand(new SellBuildingCommand(1, second.Id));
        world.Run(120);

        var queue = world.GetPlayer(1).AircraftQueue;
        Assert.True(queue.Active!.IsWaitingForPad);
        Assert.True(world.CreateSnapshotForPlayer(1).Players.Single(p => p.PlayerId == 1).AircraftQueue.IsWaitingForPad);
        int credits = world.GetPlayer(1).Credits;
        world.Run(20);
        Assert.Equal(credits, world.GetPlayer(1).Credits);
        Assert.Equal(4, Jets(world).Count);

        Jets(world)[2].Damage(10_000);
        world.Run(2);
        Assert.Null(queue.Active);
        Assert.Equal(4, Jets(world).Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HomeLostMidFlight_JetFinishesItsRun_ThenLandsAtAnotherAirfield(bool sold)
    {
        var world = WorldWithAirfield(out var home);
        var jet = world.SpawnJet();
        var backup = world.SpawnBuildingDirect(1, "airfield", new Int2(5, 45));
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(50, 30)));
        world.RunUntil(() => jet.Aircraft!.Phase == AircraftPhase.Inbound);

        if (sold) world.EnqueueCommand(new SellBuildingCommand(1, home.Id));
        else home.Damage(home.Hp);
        world.Run(2);
        Assert.Null(world.GetBuilding(home.Id));
        Assert.Equal(backup.Id, jet.Aircraft!.HomeAirfieldId);

        world.RunUntil(() => jet.Aircraft.Ammo == 0);
        world.RunUntil(() => jet.Aircraft.Phase == AircraftPhase.Parked);
        Assert.Equal(new MilliPos(5700, 46_950), jet.Pos);
    }

    [Fact]
    public void WithoutAnyPad_JetCircles_ThenTakesANewOne_OrCrashes()
    {
        var world = WorldWithAirfield(out var home);
        var jet = world.SpawnJet();
        int id = jet.Id;
        MilliPos pad = jet.Pos;
        world.EnqueueCommand(new SellBuildingCommand(1, home.Id));
        world.Run(200);
        Assert.Equal(AircraftPhase.Holding, jet.Aircraft!.Phase);
        Assert.True(jet.IsAirborne);
        Assert.InRange(jet.Pos.Distance(pad), 0, 15_000);

        var replacement = world.SpawnBuildingDirect(1, "airfield", new Int2(40, 26));
        world.RunUntil(() => jet.Aircraft.Phase == AircraftPhase.Parked);
        Assert.Equal(0, jet.Aircraft.HomelessTicks);

        world.EnqueueCommand(new SellBuildingCommand(1, replacement.Id));
        world.Run(jet.Def.Aircraft!.MaxHomelessTicks - 5);
        Assert.NotNull(world.GetUnit(id));
        world.Run(10);
        Assert.Null(world.GetUnit(id));
    }

    [Fact]
    public void HomelessJet_StillFliesStrikes_WhileItHasBombs()
    {
        var world = WorldWithAirfield(out var home);
        var jet = world.SpawnJet();
        world.EnqueueCommand(new SellBuildingCommand(1, home.Id));
        world.Run(60);
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(40, 40)));
        world.RunUntil(() => jet.Aircraft!.Ammo == 0, 300);
        world.Run(5);
        Assert.Equal(AircraftPhase.Holding, jet.Aircraft!.Phase);
    }

    [Fact]
    public void AirfieldSoldDuringLanding_SendsTheJetBackUp()
    {
        var world = WorldWithAirfield(out var home);
        var jet = world.SpawnJet();
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(40, 40)));
        world.RunUntil(() => jet.Aircraft!.Phase == AircraftPhase.Landing);
        world.Run(3);
        world.EnqueueCommand(new SellBuildingCommand(1, home.Id));
        world.Run(40);
        Assert.Equal(AircraftPhase.Holding, jet.Aircraft!.Phase);
        Assert.Equal(jet.Def.Aircraft!.CruiseAltitudeMilli, jet.Aircraft.AltitudeMilli);
    }

    [Fact]
    public void Airfield_IgnoresRallyPoints()
    {
        var world = WorldWithAirfield(out var airfield);
        world.Execute(new SetRallyPointCommand(1, airfield.Id, new Int2(40, 40)));
        Assert.Null(airfield.RallyPoint);
    }

    [Fact]
    public void AirborneJet_DoesNotBlockConstruction()
    {
        var world = WorldWithAirfield(out _);
        var site = new Int2(24, 23);
        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        world.RunUntil(() => world.CanPlaceBuilding(1, "power_plant", site));

        var jet = world.SpawnJet();
        jet.Teleport(site);
        jet.Aircraft!.AltitudeMilli = 500;
        Assert.True(world.CanPlaceBuilding(1, "power_plant", site));
        jet.Aircraft.AltitudeMilli = 0;
        Assert.False(world.CanPlaceBuilding(1, "power_plant", site));
    }

    [Fact]
    public void FreedPad_GoesToTheCirclingJet_NotToANewOne()
    {
        var world = WorldWithAirfield(out _, fastBuilds: false);
        for (int i = 0; i < 4; i++) world.SpawnJet();
        var second = world.SpawnBuildingDirect(1, "airfield", new Int2(27, 26));
        var circling = world.SpawnJet();
        Assert.Equal(second.Id, circling.Aircraft!.HomeAirfieldId);
        world.EnqueueCommand(new QueueBuildCommand(1, "bomber"));
        world.Run(100);
        world.EnqueueCommand(new SellBuildingCommand(1, second.Id));
        world.Run(120);
        Assert.True(world.GetPlayer(1).AircraftQueue.Active!.IsWaitingForPad);
        Assert.Null(circling.Aircraft.HomeAirfieldId);

        Jets(world).First(j => j != circling).Damage(10_000);
        world.Run(3);
        Assert.NotNull(circling.Aircraft.HomeAirfieldId);
        Assert.True(world.GetPlayer(1).AircraftQueue.Active!.IsWaitingForPad);
    }
}
