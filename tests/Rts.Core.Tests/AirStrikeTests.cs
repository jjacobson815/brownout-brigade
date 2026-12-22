using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Xunit;

namespace Rts.Core.Tests;

public sealed class AirStrikeTests
{
    private static SimWorld WorldWithJet(out UnitEntity jet)
    {
        var world = new SimWorld(TestRules.Load(), seed: 3);
        world.SpawnBuildingDirect(1, "airfield", new Int2(5, 5));
        jet = world.SpawnJet();
        return world;
    }

    [Fact]
    public void Jet_FliesFullSortie_ThenRearmsOnItsPad()
    {
        var world = WorldWithJet(out var jet);
        var air = jet.Aircraft!;
        MilliPos pad = jet.Pos;
        Assert.Equal(new MilliPos(5700, 6950), pad);
        Assert.False(jet.IsAirborne);

        var phases = new List<AircraftPhase> { air.Phase };
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(40, 30)));
        int explosions = 0;
        world.RunUntil(() =>
        {
            explosions += world.LastTickExplosions.Count;
            if (phases[^1] != air.Phase) phases.Add(air.Phase);
            return phases.Count > 1 && air.Phase == AircraftPhase.Parked;
        });

        Assert.Equal(
            [
                AircraftPhase.Parked, AircraftPhase.TakingOff, AircraftPhase.Inbound, AircraftPhase.BombRun,
                AircraftPhase.Returning, AircraftPhase.Landing, AircraftPhase.Parked
            ],
            phases);
        Assert.Equal(air.Ammo + explosions, jet.Def.Aircraft!.MaxAmmo);
        Assert.Equal(4, explosions);
        Assert.Equal(pad, jet.Pos);
        Assert.Equal(0, air.AltitudeMilli);
        Assert.Equal(Heading.South, jet.Heading);
        Assert.Null(air.Strike);

        world.Run(3 * jet.Def.Aircraft.RearmTicksPerBomb);
        Assert.InRange(air.Ammo, 1, 3);
        world.Run(jet.Def.Aircraft.RearmTicksPerBomb);
        Assert.Equal(jet.Def.Aircraft.MaxAmmo, air.Ammo);
        world.Run(50);
        Assert.Equal(AircraftPhase.Parked, air.Phase); // one order, one run
    }

    [Fact]
    public void Jet_CrossesWallsAndBuildings_AndDoesNotPushGroundUnits()
    {
        var world = WorldWithJet(out var jet);
        for (int y = 0; y < 64; y++) world.Map.SetTerrainBlocked(new Int2(20, y), true);
        world.SpawnBuildingDirect(1, "conyard", new Int2(14, 8));
        var bystander = world.SpawnUnitDirect(1, "harvester", new Int2(17, 7));
        MilliPos before = bystander.Pos;

        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(40, 7)));
        world.RunUntil(() => jet.Aircraft!.Phase == AircraftPhase.BombRun);

        Assert.True(jet.Pos.X > 21_000);
        Assert.Equal(before, bystander.Pos);
    }

    [Fact]
    public void BombStick_IsCentredOnAim_FromEveryDirectionAndDistance()
    {
        var rules = TestRules.Load();
        var headings = new Heading[]
        {
            new(0, 4096), new(4096, 0), new(0, -4096), new(-4096, 0), new(2896, 2896), new(-2896, 2896)
        };
        var center = new Int2(32, 32);

        foreach (var heading in headings)
        {
            for (int dy = -9; dy <= 9; dy += 3)
            {
                for (int dx = -9; dx <= 9; dx += 3)
                {
                    var world = new SimWorld(rules);
                    var jet = world.SpawnUnitDirect(1, "bomber", center);
                    jet.Heading = heading;
                    var aimTile = new Int2(center.X + dx, center.Y + dy);
                    var aim = MilliPos.FromTileCenter(aimTile, 1000);

                    world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], aimTile));
                    var impacts = new List<MilliPos>();
                    world.RunUntil(() =>
                    {
                        impacts.AddRange(world.LastTickExplosions.Select(e => e.Pos));
                        return impacts.Count == 4;
                    }, 300);

                    var middle = new MilliPos((impacts[1].X + impacts[2].X) / 2, (impacts[1].Y + impacts[2].Y) / 2);
                    Assert.True(
                        middle.Distance(aim) <= jet.Def.Bomb!.BlastRadiusMilli / 2,
                        $"Missed by {middle.Distance(aim)} from heading {heading}, offset ({dx}, {dy}).");
                }
            }
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(63, 0)]
    [InlineData(0, 63)]
    [InlineData(63, 63)]
    [InlineData(8, 7)] // the jet's own airfield
    public void MapCornersAndOwnBase_CanBeBombed_AndTheJetGetsHome(int x, int y)
    {
        var world = WorldWithJet(out var jet);
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(x, y)));
        world.RunUntil(() => jet.Aircraft!.Ammo == 0);
        world.RunUntil(() => jet.Aircraft!.Phase == AircraftPhase.Parked);
    }

    [Fact]
    public void Blast_HurtsEveryoneOnTheGround_FallingOffWithDistance()
    {
        var world = new SimWorld(TestRules.Load());
        var near = world.SpawnUnitDirect(2, "harvester", new Int2(30, 30));
        var far = world.SpawnUnitDirect(2, "harvester", new Int2(32, 30));
        var outside = world.SpawnUnitDirect(2, "harvester", new Int2(33, 30));
        var friend = world.SpawnUnitDirect(1, "harvester", new Int2(30, 31));
        var plant = world.SpawnBuildingDirect(2, "power_plant", new Int2(28, 29));
        var overhead = world.SpawnUnitDirect(1, "bomber", new Int2(30, 30));
        var bomb = overhead.Def.Bomb!;
        var bombs = new List<BombEntity>
        {
            new(99, 1, bomb, near.Pos, near.Pos, 2600, releasedAtTick: 0)
        };
        var explosions = new List<ExplosionEventSnapshot>();

        BombSystem.Step(bombs, world.Units, world.Buildings, 1000, bomb.FallTicks - 1, explosions);
        Assert.Equal(near.MaxHp, near.Hp);
        BombSystem.Step(bombs, world.Units, world.Buildings, 1000, bomb.FallTicks, explosions);

        Assert.Empty(bombs);
        Assert.Equal(near.Pos, Assert.Single(explosions).Pos);
        Assert.Equal(near.MaxHp - bomb.DamageAt(0, "heavy"), near.Hp);
        Assert.Equal(far.MaxHp - bomb.DamageAt(2000 - far.Def.RadiusMilli, "heavy"), far.Hp);
        Assert.True(far.Hp > near.Hp && far.Hp < far.MaxHp);
        Assert.Equal(outside.MaxHp, outside.Hp);
        Assert.True(friend.Hp < friend.MaxHp);
        Assert.True(plant.Hp < plant.MaxHp);
        Assert.Equal(overhead.MaxHp, overhead.Hp);
    }

    [Fact]
    public void DamageAt_FallsOffLinearly_ToTheEdgePercentage()
    {
        var bomb = TestRules.Load().GetUnit("bomber").Bomb!;
        Assert.Equal(130, bomb.DamageAt(0, "light"));
        Assert.Equal(130 * 35 / 100, bomb.DamageAt(bomb.BlastRadiusMilli, "light"));
        Assert.Equal(0, bomb.DamageAt(bomb.BlastRadiusMilli + 1, "light"));
        Assert.Equal(78, bomb.DamageAt(0, "structure"));
        Assert.Equal(104, bomb.DamageAt(0, "heavy"));
    }

    [Fact]
    public void AttackOrder_BombsEnemyUnitAndBuilding_ButNeverOwnOnes()
    {
        var world = WorldWithJet(out var jet);
        var scout = world.SpawnUnitDirect(1, "harvester", new Int2(33, 24));
        var plant = world.SpawnBuildingDirect(2, "power_plant", new Int2(30, 28));

        world.Execute(new AttackTargetCommand(1, [jet.Id], scout.Id));
        Assert.Null(jet.Aircraft!.Strike);

        world.EnqueueCommand(new AttackTargetCommand(1, [jet.Id], plant.Id));
        world.RunUntil(() => plant.Hp < plant.MaxHp);
        world.RunUntil(() => world.Bombs.Count == 0);
        Assert.InRange(plant.MaxHp - plant.Hp, 200, 312);
    }

    [Fact]
    public void MovingTarget_IsLed_SoTheStickLandsOnIt()
    {
        var world = WorldWithJet(out var jet);
        for (int y = 22; y <= 38; y += 4) world.SpawnUnitDirect(1, "harvester", new Int2(37, y)); // spotters
        var runner = world.SpawnUnitDirect(2, "harvester", new Int2(34, 38));
        world.EnqueueCommand(new AttackTargetCommand(1, [jet.Id], runner.Id));
        world.Run(60);
        world.EnqueueCommand(new MoveUnitsCommand(2, [runner.Id], new Int2(34, 22)));

        world.RunUntil(() => world.LastTickExplosions.Count > 0);
        Assert.True(runner.HasPath, "The target should still be driving when the bombs land.");
        world.RunUntil(() => world.Bombs.Count == 0);
        Assert.True(runner.MaxHp - runner.Hp >= 100, $"Only dealt {runner.MaxHp - runner.Hp}.");
    }

    [Fact]
    public void GroupOrder_TakesOffOneByOne()
    {
        var world = WorldWithJet(out var first);
        var second = world.SpawnJet();
        var third = world.SpawnJet();
        world.EnqueueCommand(new AirStrikeCommand(1, [third.Id, first.Id, second.Id], new Int2(40, 30)));

        int interval = first.Def.Aircraft!.TakeoffIntervalTicks;
        world.Step();
        Assert.True(first.IsAirborne);
        Assert.False(second.IsAirborne);
        world.Run(interval);
        Assert.True(second.IsAirborne);
        Assert.False(third.IsAirborne);
        world.Run(interval);
        Assert.True(third.IsAirborne);
    }

    [Fact]
    public void Stop_MidRun_KeepsRemainingBombs_AndReturns()
    {
        var world = WorldWithJet(out var jet);
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(40, 30)));
        world.RunUntil(() => jet.Aircraft!.Ammo == 2);

        world.Execute(new StopCommand(1, [jet.Id]));
        Assert.Equal(AircraftPhase.Returning, jet.Aircraft!.Phase);
        world.RunUntil(() => jet.Aircraft.Phase == AircraftPhase.Parked);
        Assert.Equal(2, jet.Aircraft.Ammo);
    }

    [Fact]
    public void Retarget_MidRun_DropsTheRestOnTheNewTarget()
    {
        var world = WorldWithJet(out var jet);
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(40, 30)));
        world.RunUntil(() => jet.Aircraft!.Ammo == 2);

        var newAim = MilliPos.FromTileCenter(new Int2(30, 45), 1000);
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(30, 45)));
        var impacts = new List<MilliPos>();
        world.RunUntil(() =>
        {
            impacts.AddRange(world.LastTickExplosions.Select(e => e.Pos));
            return impacts.Count == 4;
        }, 400);
        Assert.All(impacts.Take(2), p => Assert.True(p.Distance(newAim) > 8000)); // already falling when the order came
        Assert.All(impacts.Skip(2), p => Assert.InRange(p.Distance(newAim), 0, 1500));
    }

    [Fact]
    public void OrderWithEmptyRacks_IsFlownAfterRearming()
    {
        var world = WorldWithJet(out var jet);
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(40, 30)));
        world.RunUntil(() => jet.Aircraft!.Ammo == 0);

        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(20, 40)));
        world.RunUntil(() => jet.Aircraft!.Phase == AircraftPhase.Parked);
        Assert.NotNull(jet.Aircraft!.Strike);
        world.RunUntil(() => jet.Aircraft.Phase == AircraftPhase.Inbound);
        Assert.Equal(4, jet.Aircraft.Ammo);
    }

    [Fact]
    public void Stop_DuringTakeoffOrOnThePad_PutsTheJetBackDown()
    {
        var world = WorldWithJet(out var jet);
        MilliPos pad = jet.Pos;
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(40, 30)));
        world.Run(5);
        Assert.Equal(AircraftPhase.TakingOff, jet.Aircraft!.Phase);

        world.EnqueueCommand(new StopCommand(1, [jet.Id]));
        world.RunUntil(() => jet.Aircraft.Phase == AircraftPhase.Parked, 60);
        Assert.Equal(pad, jet.Pos);
        Assert.Equal(4, jet.Aircraft.Ammo);
    }

    [Fact]
    public void NewOrder_WhileLanding_TurnsTheJetAround()
    {
        var world = WorldWithJet(out var jet);
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(40, 30)));
        world.RunUntil(() => jet.Aircraft!.Ammo == 2);
        world.EnqueueCommand(new StopCommand(1, [jet.Id]));
        world.RunUntil(() => jet.Aircraft!.Phase == AircraftPhase.Landing);

        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(30, 45)));
        world.RunUntil(() => jet.Aircraft!.Ammo == 0, 400);
    }

    [Fact]
    public void TargetKilledInSight_CallsOffTheStrike()
    {
        var world = WorldWithJet(out var jet);
        world.SpawnUnitDirect(1, "harvester", new Int2(38, 30));
        var target = world.SpawnUnitDirect(2, "harvester", new Int2(42, 30));
        world.EnqueueCommand(new AttackTargetCommand(1, [jet.Id], target.Id));
        world.RunUntil(() => jet.Aircraft!.Phase == AircraftPhase.Inbound);

        target.Damage(target.Hp);
        world.Run(2);

        Assert.Null(jet.Aircraft!.Strike);
        world.RunUntil(() => jet.Aircraft.Phase == AircraftPhase.Parked);
        Assert.Equal(4, jet.Aircraft.Ammo);
    }

    [Fact]
    public void ParkedEnemyJet_CanBeBombed_ButTheStrikeEndsIfItTakesOff()
    {
        var world = WorldWithJet(out var jet);
        world.SpawnBuildingDirect(2, "airfield", new Int2(40, 40));
        var victim = world.SpawnJet(2);
        world.SpawnUnitDirect(1, "harvester", new Int2(42, 45));
        world.Execute(new AttackTargetCommand(1, [jet.Id], victim.Id));
        Assert.NotNull(jet.Aircraft!.Strike);

        world.EnqueueCommand(new AirStrikeCommand(2, [victim.Id], new Int2(20, 50)));
        world.Run(3);
        Assert.Null(jet.Aircraft.Strike);

        // An airborne jet is not a valid bombing target in the first place.
        world.Execute(new AttackTargetCommand(1, [jet.Id], victim.Id));
        Assert.Null(jet.Aircraft.Strike);
    }

    [Fact]
    public void MoveAndAttackMove_AreIgnoredByAircraft_AndStrikesByGroundUnits()
    {
        var world = WorldWithJet(out var jet);
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(12, 12));

        world.EnqueueCommand(new MoveUnitsCommand(1, [jet.Id, tank.Id], new Int2(20, 20)));
        world.EnqueueCommand(new AttackMoveCommand(1, [jet.Id], new Int2(20, 20)));
        world.Run(5);
        Assert.Equal(AircraftPhase.Parked, jet.Aircraft!.Phase);
        Assert.True(tank.HasPath);

        world.Execute(new StopCommand(1, [tank.Id]));
        world.Execute(new AirStrikeCommand(1, [tank.Id], new Int2(20, 20)));
        Assert.False(tank.HasPath);
    }

    [Fact]
    public void Strikes_OutsideTheMapOrWithAnotherPlayersJets_AreIgnored()
    {
        var world = WorldWithJet(out var jet);
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(64, 10)));
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(-1, 10)));
        world.EnqueueCommand(new AirStrikeCommand(2, [jet.Id], new Int2(10, 10)));
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id + 500], new Int2(10, 10)));
        world.Run(2);
        Assert.Null(jet.Aircraft!.Strike);
    }

    [Fact]
    public void Bombs_LandEvenIfTheJetIsShotDown()
    {
        var world = WorldWithJet(out var jet);
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(40, 30)));
        world.RunUntil(() => world.Bombs.Count == 2);
        jet.Damage(jet.Hp);
        world.Step();

        Assert.Null(world.GetUnit(jet.Id));
        var crash = Assert.Single(world.LastTickDestructions);
        Assert.Equal(jet.Def.Aircraft!.CruiseAltitudeMilli, crash.AltitudeMilli);
        int explosions = 0;
        world.RunUntil(() => (explosions += world.LastTickExplosions.Count) == 2, 30);
        Assert.Empty(world.Bombs);
    }

    [Fact]
    public void FirstTakeoff_LiftsStraightUp_FromAStandstill()
    {
        var world = WorldWithJet(out var jet);
        MilliPos pad = jet.Pos;
        Assert.Equal(0, jet.Aircraft!.SpeedMilli);
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(60, 7)));
        world.Run(8);
        Assert.InRange(jet.Aircraft.AltitudeMilli, 1000, jet.Def.Aircraft!.CruiseAltitudeMilli / 2);
        Assert.Equal(pad, jet.Pos);
    }

    /// <summary>Strikes at every distance and bearing around the base, some of which end with the pad inside the turn circle.</summary>
    [Fact]
    public void Jet_AlwaysGetsHome_FromStrikesCloseToItsPad()
    {
        var rules = TestRules.Load();
        for (int dy = -8; dy <= 8; dy += 2)
        {
            for (int dx = -8; dx <= 8; dx += 2)
            {
                var world = new SimWorld(rules, seed: 3);
                world.SpawnBuildingDirect(1, "airfield", new Int2(28, 28));
                var jet = world.SpawnJet();
                world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(31 + dx, 29 + dy)));
                world.RunUntil(() => jet.Aircraft!.Ammo == 0, 400);
                world.RunUntil(() => jet.Aircraft!.Phase == AircraftPhase.Parked, 200);
            }
        }
    }

    [Fact]
    public void AirfieldRebuiltRightBelowACirclingJet_CanBeLandedOn()
    {
        var world = WorldWithJet(out var jet);
        world.SpawnBuildingDirect(1, "conyard", new Int2(20, 20));
        world.EnqueueCommand(new SellBuildingCommand(1, jet.Aircraft!.HomeAirfieldId!.Value));
        world.Run(120);
        Assert.Equal(AircraftPhase.Holding, jet.Aircraft.Phase);
        world.SpawnBuildingDirect(1, "airfield", new Int2(5, 5));
        world.RunUntil(() => jet.Aircraft.Phase == AircraftPhase.Parked, 300);
    }

    [Fact]
    public void RepeatingAnOrder_NeitherSpeedsUpTheBombs_NorTheTakeoffs()
    {
        var world = WorldWithJet(out var first);
        var second = world.SpawnJet();
        world.SpawnUnitDirect(1, "harvester", new Int2(37, 28));
        var plant = world.SpawnBuildingDirect(2, "power_plant", new Int2(40, 30));
        int[] jets = [first.Id, second.Id];
        world.Step();

        var takeoffs = new Dictionary<int, int>();
        var drops = new List<int>();
        int ammo = first.Aircraft!.Ammo;
        for (int tick = 0; tick < 300 && first.Aircraft.Ammo > 0; tick++)
        {
            world.EnqueueCommand(new AttackTargetCommand(1, jets, plant.Id));
            world.Step();
            foreach (var jet in new[] { first, second }) if (jet.IsAirborne) takeoffs.TryAdd(jet.Id, tick);
            if (first.Aircraft.Ammo < ammo) drops.Add(tick);
            ammo = first.Aircraft.Ammo;
        }

        Assert.Equal(first.Def.Aircraft!.TakeoffIntervalTicks, takeoffs[second.Id] - takeoffs[first.Id]);
        Assert.Equal(4, drops.Count);
        Assert.All(drops.Zip(drops.Skip(1)), pair => Assert.Equal(first.Def.Bomb!.ReleaseIntervalTicks, pair.Second - pair.First));
    }

    [Fact]
    public void ChangingTheTarget_KeepsWaitingJetsInLine()
    {
        var world = WorldWithJet(out var first);
        var second = world.SpawnJet();
        int[] jets = [first.Id, second.Id];
        for (int i = 0; i < 12; i++) world.Execute(new AirStrikeCommand(1, jets, new Int2(40, 20 + i)));
        Assert.True(first.IsAirborne);
        Assert.False(second.IsAirborne);
        world.Run(3);
        Assert.True(second.IsAirborne);
    }

    /// <summary>Some rhythms used to throw the jet's lead off every time, so it circled a target in full view forever.</summary>
    [Fact]
    public void TargetThatKeepsDoublingBack_StillGetsBombed()
    {
        var rules = TestRules.Load();
        foreach (string def in new[] { "light_tank", "harvester" })
        {
            for (int period = 28; period < 52; period++)
            {
                var world = new SimWorld(rules, seed: 3);
                world.SpawnBuildingDirect(1, "airfield", new Int2(5, 5));
                var jet = world.SpawnJet();
                world.SpawnBuildingDirect(1, "conyard", new Int2(30, 22));
                world.SpawnBuildingDirect(1, "conyard", new Int2(30, 38));
                var target = world.SpawnUnitDirect(2, def, new Int2(31, 31));
                world.EnqueueCommand(new AttackTargetCommand(1, [jet.Id], target.Id));
                int tick = 0;
                world.RunUntil(() =>
                {
                    if (tick % period == 0)
                    {
                        int side = tick / period % 2 == 0 ? 4 : -4;
                        world.EnqueueCommand(new MoveUnitsCommand(2, [target.Id], new Int2(31 + side, 31)));
                    }
                    tick++;
                    return jet.Aircraft!.Ammo < 4;
                }, 1000);
            }
        }
    }

    [Fact]
    public void BlastFromBehindAWall_IsReportedToWhoeverItHurts()
    {
        var world = WorldWithJet(out _);
        for (int y = 0; y < 64; y++) world.Map.SetTerrainOpaque(new Int2(41, y), true);
        var victim = world.SpawnUnitDirect(2, "harvester", new Int2(40, 30));
        victim.Harvester!.IsHalted = true;
        world.EnqueueCommand(new AirStrikeCommand(1, [world.Units[0].Id], new Int2(42, 30)));
        bool sawHiddenBlast = false;
        for (int i = 0; i < 250; i++)
        {
            int hp = victim.Hp;
            world.Step();
            var view = world.CreateSnapshotForPlayer(2);
            if (victim.Hp < hp) Assert.NotEmpty(view.RecentExplosions);
            sawHiddenBlast |= view.RecentExplosions.Any(e => !world.GetVisibility(2).IsVisible(e.Pos.ToTile(1000)));
            Assert.All(view.RecentExplosions, e => Assert.Empty(e.HurtPlayerIds));
        }
        Assert.True(sawHiddenBlast);
    }
}
