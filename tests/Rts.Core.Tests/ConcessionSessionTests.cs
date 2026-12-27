using Rts.Core.Math;
using Rts.Core.Replay;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

public sealed class ConcessionSessionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bb-concession-" + Guid.NewGuid().ToString("N"));
    private string Save => Path.Combine(_dir, "match.save");
    private const string Fixture = """
        {"id":"concession_fixture","name":"Concession fixture","description":"Isolated test map","width":96,"height":96,
        "starts":[{"playerId":1,"conyard":[4,4],"placements":[
        {"kind":"unit","id":"heavy_tank","tile":[19,20]},{"kind":"unit","id":"heavy_tank","tile":[19,21]},
        {"kind":"unit","id":"heavy_tank","tile":[19,22]},{"kind":"unit","id":"heavy_tank","tile":[19,23]},
        {"kind":"unit","id":"heavy_tank","tile":[18,20]},{"kind":"unit","id":"heavy_tank","tile":[18,21]}]},
        {"playerId":2,"conyard":[22,20],"placements":[{"kind":"building","id":"power_plant","tile":[89,89]}]}],
        "ore":[],"blocked":[],"opaque":[]}
        """;

    public ConcessionSessionTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "maps"));
        string data = MissionSystemTests.ResolveDataDirectory();
        foreach (string file in new[] {"rules.json", "ai.json"})
            File.Copy(Path.Combine(data, file), Path.Combine(_dir, file));
        File.WriteAllText(Path.Combine(_dir, "maps", "concession_fixture.json"), Fixture);
    }

    private MatchSaveSession Create() => MatchSaveSession.Create(_dir, "concession_fixture", "easy", 606);

    private static void AttackYard(MatchSaveSession session)
    {
        var ids = session.World.Units.Where(u=>u.OwnerId==1).Select(u=>u.Id).ToArray();
        session.Submit(new AttackMoveCommand(1, ids, new Int2(21,20)));
    }

    private static void ReachOffer(MatchSaveSession session)
    {
        AttackYard(session);
        for(int i=0;i<2400 && !session.ConcessionOffered && session.World.Match.Phase==MatchPhase.InProgress;i++)
            session.Step();
        Assert.True(session.ConcessionOffered, $"tick {session.World.CurrentTick}; remaining {string.Join(',',session.World.Buildings.Where(b=>b.OwnerId==2).Select(b=>b.DefId))}");
    }

    [Fact]
    public void AcceptPendingSaveAndCompletedWatchReplayMatchExactly()
    {
        var live = Create();
        ReachOffer(live);
        Assert.Throws<ReplayValidationException>(()=>live.Submit(new AcceptConcessionCommand(1,1)));
        var before = live.World.ComputeStateHash();
        live.DecideConcession(true);
        Assert.False(live.ConcessionOffered);
        live.DecideConcession(true);
        Assert.Single(live.World.CommandQueue.SnapshotPending().OfType<AcceptConcessionCommand>());
        live.Save(Save);
        var restored = MatchSaveSession.Restore(Save,_dir);
        Assert.Equal(before,restored.World.ComputeStateHash());
        Assert.Single(restored.World.CommandQueue.SnapshotPending().OfType<AcceptConcessionCommand>());
        live.Step();restored.Step();
        Assert.Equal(1,live.World.Match.WinnerPlayerId);
        Assert.Equal(2,live.World.Match.ConcededPlayerId);
        Assert.Equal(live.World.ComputeStateHash(),restored.World.ComputeStateHash());
        var playback=live.WatchCompletedMatch();
        while(playback.Step()) {}
        Assert.Equal(live.World.ComputeStateHash(),playback.World.ComputeStateHash());
        Assert.Equal(2,playback.World.Match.ConcededPlayerId);
        Assert.Equal(live.World.Match.EndedAtTick,playback.World.Match.EndedAtTick);
    }

    [Fact]
    public void DeclineDoesNotRecordAnyCommandOrChangeSaveOrNaturalOutcome()
    {
        var live=Create();var control=Create();
        ReachOffer(live);ReachOffer(control);
        live.Save(Save);var before=File.ReadAllBytes(Save);
        live.DecideConcession(false);
        live.Save(Save);
        Assert.Equal(before,File.ReadAllBytes(Save));
        Assert.False(live.ConcessionOffered);
        Assert.Empty(live.World.CommandQueue.SnapshotPending().OfType<AcceptConcessionCommand>());
        foreach(var s in new[]{live,control})
        {
            var ids=s.World.Units.Where(u=>u.OwnerId==1).Select(u=>u.Id).ToArray();
            s.Submit(new AttackMoveCommand(1,ids,new Int2(88,88)));
        }
        for(int i=0;i<6000 && live.World.Match.Phase==MatchPhase.InProgress;i++)
        {
            live.Step();control.Step();
            Assert.False(live.ConcessionOffered);
            Assert.Equal(control.World.ComputeStateHash(),live.World.ComputeStateHash());
        }
        Assert.Equal(1,live.World.Match.WinnerPlayerId);
        Assert.Null(live.World.Match.ConcededPlayerId);
        Assert.Equal(control.World.Match.EndedAtTick,live.World.Match.EndedAtTick);
    }

    [Fact]
    public void RecorderOnlyWritesFourForExplicitAcceptanceAndRejectsWrongVersion()
    {
        var a=Create(); ReachOffer(a);
        var recorder=ReplayRecorder.ForWorld(a.World,a.Seed,a.Map.Id);
        var ordinary=recorder.Build();
        Assert.Equal(3,ordinary.FormatVersion);
        recorder.RecordCommand(a.World.CurrentTick,new AcceptConcessionCommand(1,2));
        var accepted=recorder.Build();
        Assert.Equal(4,accepted.FormatVersion);
        var read=ReplayData.FromJson(accepted.ToJson());
        Assert.IsType<AcceptConcessionCommand>(read.TickCommands.Single().Commands.Single());
        foreach(int version in new[]{1,2,3})
            Assert.Throws<ReplayValidationException>(()=>(accepted with{FormatVersion=version}).ToJson());
        Assert.Throws<ReplayValidationException>(()=>(ordinary with{FormatVersion=4}).ToJson());
        Assert.Throws<ReplayValidationException>(()=>ReplayData.FromJson(accepted.ToJson().Replace("\"formatVersion\":4","\"formatVersion\":3")));
    }

    public void Dispose() { if(Directory.Exists(_dir)) Directory.Delete(_dir,true); }
}
