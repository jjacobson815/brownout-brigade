using Rts.Core.AI;
using Rts.Core.Math;
using Rts.Core.Missions;
using Rts.Core.Simulation;
using Xunit;
using Xunit.Abstractions;

namespace Rts.Core.Tests;

public sealed class ConcessionEligibilityTests(ITestOutputHelper output)
{
    private static SimWorld Residual()
    {
        var w = new SimWorld(TestRules.Load(), seed: 42, mapWidth: 48, mapHeight: 48, 1, 2);
        w.SpawnBuildingDirect(1, "conyard", new Int2(3,3));
        w.SpawnBuildingDirect(2, "power_plant", new Int2(40,40));
        w.Step();
        return w;
    }

    [Fact]
    public void OnlyResidualOwnStateForConsecutiveTwentySecondsCanOffer()
    {
        var w = Residual();
        Assert.True(ConcessionEligibility.HasNoRecovery(w, 2));
        var hash = w.ComputeStateHash();
        Assert.False(w.CanAcceptConcession(1, 2));
        for (int i = 0; i < 500; i++) Assert.False(w.CanAcceptConcession(1, 2));
        Assert.Equal(hash, w.ComputeStateHash());
        int threshold = 20 * w.Rules.Sim.TickRateHz;
        for (int i = 1; i <= threshold; i++)
        {
            w.Step();
            Assert.Equal(i == threshold, w.CanAcceptConcession(1, 2));
        }
        w.SpawnUnitDirect(2, "infantry", new Int2(30,30));
        Assert.False(w.CanAcceptConcession(1, 2));
        w.Step();
        Assert.False(w.CanAcceptConcession(1, 2));
    }

    [Fact]
    public void RemoteLastStructureOffersBeforeNormalEliminationWithoutChangingAnyTick()
    {
        SimWorld Create()
        {
            var w = new SimWorld(TestRules.Load(), seed: 606, mapWidth: 96, mapHeight: 96, 1, 2);
            w.SpawnBuildingDirect(1, "conyard", new Int2(3,3));
            var unit = w.SpawnUnitDirect(1, "heavy_tank", new Int2(7,7));
            w.SpawnBuildingDirect(2, "power_plant", new Int2(89,89));
            // A ground exploration order, not an unseen entity target.
            w.EnqueueCommand(new AttackMoveCommand(1, [unit.Id], new Int2(88,88)));
            return w;
        }
        var control = Create();
        var observed = Create();
        int firstOffer = -1;
        Assert.Equal(control.ComputeStateHash(), observed.ComputeStateHash());
        for (int i = 0; i < 6000 && control.Match.Phase == MatchPhase.InProgress; i++)
        {
            control.Step();
            observed.Step();
            if (firstOffer < 0 && observed.CanAcceptConcession(1, 2))
                firstOffer = observed.CurrentTick;
            Assert.Equal(control.ComputeStateHash(), observed.ComputeStateHash());
        }
        Assert.Equal(MatchPhase.Ended, control.Match.Phase);
        Assert.Equal(1, control.Match.WinnerPlayerId);
        Assert.True(firstOffer > 0 && firstOffer + 20 * observed.Rules.Sim.TickRateHz < observed.CurrentTick,
            $"expected early offer, observed {firstOffer}, final {observed.CurrentTick}");
        Assert.Equal(control.Match.EndedAtTick, observed.Match.EndedAtTick);
        output.WriteLine($"firstOffer={firstOffer} normalEnd={observed.CurrentTick} winner={observed.Match.WinnerPlayerId} everyTickEqual=true");
    }

    [Theory]
    [InlineData("conyard")]
    [InlineData("barracks")]
    [InlineData("war_factory")]
    [InlineData("pillbox")]
    [InlineData("airfield")]
    public void AnyRecoveryOrDefenseStructureBlocks(string def)
    {
        var w = Residual();
        w.SpawnBuildingDirect(2, def, new Int2(32,32), spawnAttachedUnit: false);
        Assert.False(ConcessionEligibility.HasNoRecovery(w, 2));
    }

    [Theory]
    [InlineData("infantry")]
    [InlineData("bomber")]
    public void AnyLivingOwnUnitBlocks(string def)
    {
        var w = Residual();
        w.SpawnUnitDirect(2, def, new Int2(35,35));
        Assert.False(ConcessionEligibility.HasNoRecovery(w, 2));
    }

    [Fact]
    public void RefineryMinerAndCashAreNotRecoveryWithoutYardOrProducer()
    {
        var w = Residual();
        w.SpawnBuildingDirect(2, "refinery", new Int2(32,32), spawnAttachedUnit: false);
        w.SpawnUnitDirect(2, "harvester", new Int2(36,36));
        w.SetPlayerCredits(2, int.MaxValue);
        Assert.True(ConcessionEligibility.HasNoRecovery(w, 2));
        Assert.False(ConcessionEligibility.HasNoRecovery(w, 99));
        Assert.False(ConcessionEligibility.HasNoRecovery(w, 1));
    }

    [Fact]
    public void AcceptedConcessionEndsNormallyAndHasExplicitReplayReason()
    {
        var w = Residual();
        for (int t=0;t<1000 && !w.CanAcceptConcession(1,2);t++) w.Step();
        Assert.True(w.CanAcceptConcession(1,2));
        int tick = w.CurrentTick;
        w.EnqueueCommand(new AcceptConcessionCommand(1, 2));
        w.Step();
        Assert.Equal(MatchPhase.Ended, w.Match.Phase);
        Assert.Equal(1, w.Match.WinnerPlayerId);
        Assert.Equal(2, w.Match.ConcededPlayerId);
        Assert.Equal(tick, w.Match.EndedAtTick);
        Assert.Equal(2, w.CreateSnapshotForPlayer(1).Match.ConcededPlayerId);
        Assert.True(w.GetPlayer(2).IsDefeated);
    }

    [Fact]
    public void PrematureOrInvalidCommandCannotEndMatch()
    {
        var w = Residual();
        w.EnqueueCommand(new AcceptConcessionCommand(1, 2));
        w.EnqueueCommand(new AcceptConcessionCommand(2, 1));
        w.Step();
        Assert.Equal(MatchPhase.InProgress, w.Match.Phase);
        Assert.Null(w.Match.ConcededPlayerId);
        for (int t=0;t<1000 && !w.CanAcceptConcession(1,2);t++) w.Step();
        Assert.True(w.CanAcceptConcession(1,2));
        w.EnqueueCommand(new AcceptConcessionCommand(1, 99));
        w.EnqueueCommand(new AcceptConcessionCommand(1, 1));
        w.Step();
        Assert.Equal(MatchPhase.InProgress, w.Match.Phase);
    }
    [Fact]
    public void InFlightOwnBombAndQueuedWorkStillBlock()
    {
        var w=Residual();
        var bomb=w.Rules.GetUnit("bomber").Bomb!;
        var bombs=(List<Rts.Core.Units.BombEntity>)w.Bombs;
        bombs.Add(new Rts.Core.Units.BombEntity(123,2,bomb,default,default,2600,w.CurrentTick));
        Assert.False(ConcessionEligibility.HasNoRecovery(w,2));
        bombs.Clear();
        bombs.Add(new Rts.Core.Units.BombEntity(123,1,bomb,default,default,2600,w.CurrentTick));
        Assert.True(ConcessionEligibility.HasNoRecovery(w,2));
        var queue=w.GetPlayer(2).InfantryQueue;
        var def=w.Rules.GetUnit("infantry");
        Assert.True(queue.TryEnqueue(def.Id,def.Cost,def.BuildTicks));
        Assert.True(queue.TryEnqueue(def.Id,def.Cost,def.BuildTicks));
        Assert.False(ConcessionEligibility.HasNoRecovery(w,2));
    }

    [Fact]
    public void NaturalDefeatOnAcceptanceTickTakesPrecedence()
    {
        var w=Residual();
        for(int i=0;i<1000 && !w.CanAcceptConcession(1,2);i++)w.Step();
        Assert.True(w.CanAcceptConcession(1,2));
        w.EnqueueCommand(new AcceptConcessionCommand(1,2));
        w.Buildings.Single(b=>b.OwnerId==1).Hp=0; // simultaneous terminal fixture
        w.Step();
        Assert.Equal(2,w.Match.WinnerPlayerId);
        Assert.Null(w.Match.ConcededPlayerId);
    }

    [Fact]
    public void MissionNeverOffersOrAcceptsConcession()
    {
        var session=Rts.Core.Replay.MatchSaveSession.Create(MissionSystemTests.ResolveDataDirectory(),
            "switchyard","easy",101,"first_shift");
        var w=session.World;
        for(int i=0;i<500 && w.Match.Phase==MatchPhase.InProgress;i++) session.Step();
        Assert.False(session.ConcessionOffered);
        Assert.False(ConcessionEligibility.HasNoRecovery(w,2));
        Assert.Throws<Rts.Core.Replay.ReplayValidationException>(()=>session.Submit(new AcceptConcessionCommand(1,2)));
    }

    [Fact]
    public void GenericFormatFourReplayReproducesAcceptedConcession()
    {
        var original=Residual();
        var recorder=Rts.Core.Replay.ReplayRecorder.ForWorld(original,42,"residual");
        recorder.RecordInitialCheckpoint(original);
        for(int i=0;i<1000 && !original.CanAcceptConcession(1,2);i++) recorder.CaptureAndStep(original);
        Assert.True(original.CanAcceptConcession(1,2));
        original.EnqueueCommand(new AcceptConcessionCommand(1,2));
        recorder.CaptureAndStep(original);
        var replay=Rts.Core.Replay.ReplayData.FromJson(recorder.Build(original).ToJson());
        Assert.Equal(4,replay.FormatVersion);
        var played=Residual();
        var verdict=new Rts.Core.Replay.ReplayPlayer(replay,played.Rules).PlayToEnd(played);
        Assert.True(verdict.IsMatch);
        Assert.Equal(original.ComputeStateHash(),played.ComputeStateHash());
        Assert.Equal(2,played.Match.ConcededPlayerId);
    }

}
