using Godot;
using Rts.Core.Math;
using Rts.Core.Missions;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.Units;

namespace Rts.GodotApp;

/// <summary>Actual Godot sound resource, voice, local snapshot and settings checks.</summary>
public partial class SkirmishAudioSmoke : Node
{
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        GD.Print($"PASS {label}");
    }

    public override void _Ready() => CallDeferred(nameof(Run));

    private static SkirmishSound[] Cues(SimSnapshot before, SimSnapshot after)
    {
        var cues = new List<SkirmishSound>();
        SkirmishSoundCues.Observe(before, after, 1, cues.Add);
        return cues.ToArray();
    }

    private static void SnapshotChecks()
    {
        var rules = RulesDatabase.LoadFromFile(Path.Combine(SkirmishLaunch.DataDirectory(), "rules.json"));
        var world = new SimWorld(rules, seed: 9, mapWidth: 48, mapHeight: 48, 1, 2, 3);
        var own = world.SpawnBuildingDirect(1, "conyard", new Int2(2, 2));
        world.SpawnBuildingDirect(2, "conyard", new Int2(40, 40));
        world.SpawnBuildingDirect(3, "conyard", new Int2(40, 2));
        world.SpawnUnitDirect(2, "light_tank", new Int2(35, 20));
        world.SpawnUnitDirect(3, "light_tank", new Int2(37, 20));
        var before = world.CreateSnapshotForPlayer(1);
        bool hiddenFight = false;
        for (int i = 0; i < 120; i++)
        {
            world.Step();
            var after = world.CreateSnapshotForPlayer(1);
            Check(Cues(before, after).All(cue => cue is not (SkirmishSound.Rifle or SkirmishSound.Rocket or
                SkirmishSound.Cannon or SkirmishSound.Flak or SkirmishSound.Bomb)), "hidden fight produces no weapon sound");
            if (world.CreateSnapshot().RecentAttacks.Count > 0)
            {
                hiddenFight = true;
                Check(after.RecentAttacks.Count == 0, "real unseen attacks filtered");
                Check(Cues(before, world.CreateSnapshot()).Length == 0, "reject omniscient snapshot");
                break;
            }
            before = after;
        }
        Check(hiddenFight, "hidden fight actually happened");

        var known = world.CreateSnapshotForPlayer(1);
        var tile = MilliPos.FromTileCenter(new Int2(3, 3), known.MilliPerTile);
        var unseen = MilliPos.FromTileCenter(new Int2(35, 20), known.MilliPerTile);
        var visibleAttack = new AttackEventSnapshot(own.Id, 1, tile, tile, 1, 2, "small_arms", 0);
        var masked = new AttackEventSnapshot(0, 0, tile, tile, 1, 1, "flak", 0, IsFromHidden: true);
        var hiddenBomb = new ExplosionEventSnapshot(2, unseen, 1000, []);
        var ownBomb = new ExplosionEventSnapshot(1, unseen, 1000, []);
        var next = known with { CurrentTick = known.CurrentTick + 1, RecentAttacks = [masked], RecentExplosions = [hiddenBomb], RecentDestructions = [] };
        Check(Cues(known, next).Length == 0, "masked shooter and unseen blast reveal no audible weapon type");
        Check(Cues(known, next with { RecentAttacks = [visibleAttack], RecentExplosions = [ownBomb] }).SequenceEqual(
            new[] { SkirmishSound.Rifle, SkirmishSound.Bomb }), "known rifle and own detonation play");
        var damaged = next with { Buildings = next.Buildings.Select(b => b.Id == own.Id ? b with { Hp = b.Hp - 1 } : b).ToArray() };
        Check(Cues(known, damaged).SequenceEqual(new[] { SkirmishSound.BaseAttack }), "our damaged base alerts without hidden weapon");
        var low = next with { Players = next.Players.Select(p => p.PlayerId == 1 ? p with { IsLowPower = true } : p).ToArray() };
        Check(Cues(known, low).Contains(SkirmishSound.LowPower), "local low power transition");
        Check(!Cues(low, low with { CurrentTick = low.CurrentTick + 1 }).Contains(SkirmishSound.LowPower), "no repeated low power every tick");
        Check(Cues(known, next with { Match = new MatchSnapshot(MatchPhase.Ended, 1, next.CurrentTick) }).Contains(SkirmishSound.Victory), "local victory");
        Check(Cues(known, next with { Match = new MatchSnapshot(MatchPhase.Ended, 2, next.CurrentTick) }).Contains(SkirmishSound.Defeat), "local defeat");
        Check(Cues(next, next).Length == 0, "duplicate tick is silent");
        var oldSetup = world.CreateSnapshotForPlayer(1);
        world.SpawnBuildingDirect(1, "power_plant", new Int2(7, 3));
        world.SpawnUnitDirect(1, "light_tank", new Int2(6, 6));
        world.Step();
        var newSetup = world.CreateSnapshotForPlayer(1);
        var arrivals = Cues(oldSetup, newSetup);
        Check(arrivals.Contains(SkirmishSound.BuildingPlaced) && arrivals.Contains(SkirmishSound.UnitReady),
            "actual newly added own building and unit produce arrival cues");

        // Actual filtered fog-hit event (the warhead is deliberately still present).
        var flakWorld = new SimWorld(rules, playerIds: [1, 2, 3]);
        flakWorld.SpawnBuildingDirect(2, "power_plant", new Int2(50, 30));
        flakWorld.SpawnBuildingDirect(2, "flak_turret", new Int2(40, 30));
        var jet = flakWorld.SpawnUnitDirect(1, "bomber", new Int2(20, 30));
        flakWorld.SpawnUnitDirect(3, "harvester", new Int2(43, 30));
        flakWorld.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(45, 30)));
        bool maskedShot = false;
        for (int i = 0; i < 200; i++)
        {
            var old = flakWorld.CreateSnapshotForPlayer(1);
            flakWorld.Step();
            var victim = flakWorld.CreateSnapshotForPlayer(1);
            if (victim.RecentAttacks.Any(a => a.IsFromHidden))
            {
                maskedShot = true;
                Check(!Cues(old, victim).Contains(SkirmishSound.Flak), "actual fog-masked flak cannot be heard");
                break;
            }
        }
        Check(maskedShot, "actual fog-masked event witnessed");
    }

    private static SkirmishSound NewCue(string name)
    {
        Check(Enum.TryParse<SkirmishSound>(name, out var cue), "cue exists " + name);
        return cue;
    }

    private static void MissingCueChecks()
    {
        var ready = NewCue("BuildingReady");
        var cash = NewCue("NotEnoughCash");
        var restored = NewCue("PowerRestored");
        var changed = NewCue("MissionGoalChanged");
        var minerHit = NewCue("MinerAttack");
        var rules = RulesDatabase.LoadFromFile(Path.Combine(SkirmishLaunch.DataDirectory(), "rules.json"));
        var world = new SimWorld(rules, seed: 2026, mapWidth: 48, mapHeight: 48, 1, 2);
        var yard = world.SpawnBuildingDirect(1, "conyard", new Int2(2, 2));
        world.SpawnBuildingDirect(2, "conyard", new Int2(40, 40));
        var miner = world.SpawnUnitDirect(1, "harvester", new Int2(7, 3));
        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        var old = world.CreateSnapshotForPlayer(1);
        bool readyWitness = false;
        for (int i = 0; i < 400; i++)
        {
            world.Step();
            var next = world.CreateSnapshotForPlayer(1);
            var cues = Cues(old, next);
            if (next.GetPlayer(1)!.BuildingQueue.IsReady)
            {
                Check(cues.Count(c => c == ready) == 1, "actual own construction READY transition");
                world.Step();
                Check(!Cues(next, world.CreateSnapshotForPlayer(1)).Contains(ready), "held READY is silent");
                readyWitness = true;
                break;
            }
            Check(!cues.Contains(ready), "unfinished construction silent");
            old = next;
        }
        Check(readyWitness, "actual construction completed");

        // As in IdleStatusSmoke, seed the fixture wallet, not the queue's
        // state: the real simulation must establish the credit shortage.
        world.SpawnBuildingDirect(1, "barracks", new Int2(7, 7));
        typeof(PlayerState).GetProperty(nameof(PlayerState.Credits))!.SetValue(world.GetPlayer(1), 0);
        var beforeShortage = world.CreateSnapshotForPlayer(1);
        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        world.Step();
        var afterShortage = world.CreateSnapshotForPlayer(1);
        Check(afterShortage.GetPlayer(1)!.InfantryQueue.IsPausedNoCredits &&
            Cues(beforeShortage, afterShortage).Contains(cash), "actual drip-spend queue stalls and cues");
        Check(afterShortage.GetPlayer(1)!.IsLowPower, "actual fixture is low on power");
        world.SpawnBuildingDirect(1, "power_plant", new Int2(12, 8));
        world.Step();
        var recovered = world.CreateSnapshotForPlayer(1);
        Check(!recovered.GetPlayer(1)!.IsLowPower && Cues(afterShortage, recovered).Contains(restored),
            "actual restored power transition cues");
        var known = world.CreateSnapshotForPlayer(1) with
        { RecentAttacks = [], RecentExplosions = [], RecentDestructions = [] };
        var player = known.GetPlayer(1)! with
        { InfantryQueue = known.GetPlayer(1)!.InfantryQueue with { ActiveDefId = null, IsPausedNoCredits = false } };
        known = known with { Players = known.Players.Select(p => p.PlayerId == 1 ? player : p).ToArray() };
        SimSnapshot WithPlayer(PlayerSnapshot p, SimSnapshot? prev = null) =>
            (prev ?? known) with { CurrentTick = (prev ?? known).CurrentTick + 1,
                Players = (prev ?? known).Players.Select(x => x.PlayerId == 1 ? p : x).ToArray() };
        var paused = player.InfantryQueue with { ActiveDefId = "infantry", IsPausedNoCredits = true };
        var noCash = WithPlayer(player with { InfantryQueue = paused });
        Check(Cues(known, noCash).Count(c => c == cash) == 1, "own production newly paused for cash");
        Check(!Cues(noCash, WithPlayer(noCash.GetPlayer(1)!, noCash)).Contains(cash), "held NO $ is silent");
        var reopened = WithPlayer(noCash.GetPlayer(1)! with { InfantryQueue = paused with { IsPausedNoCredits = false } }, noCash);
        Check(Cues(reopened, WithPlayer(noCash.GetPlayer(1)!, reopened)).Contains(cash), "renewed cash shortage alerts");
        var defenses = WithPlayer(player with { DefenseQueue = player.DefenseQueue with { ActiveDefId = "pillbox", IsReady = true } });
        Check(Cues(known, defenses).Contains(ready), "own defense READY also alerts");
        var low = WithPlayer(player with { IsLowPower = true });
        Check(Cues(known, low).Contains(SkirmishSound.LowPower), "own low power transition");
        Check(Cues(low, WithPlayer(player with { IsLowPower = false }, low)).Contains(restored), "own power restored transition");
        Check(!Cues(known, WithPlayer(player with { IsLowPower = false })).Contains(restored), "normal power does not repeat");
        var goal = new MissionGoalSnapshot("build_power", "Build a Power Plant", MissionGoalRole.Win, MissionGoalStatus.Pending, 0, 1);
        var mission = known with { Mission = new MissionSnapshot("first_shift", "First Shift", "", known.CurrentTick, [goal]) };
        var progress = mission with { CurrentTick = mission.CurrentTick + 1, Mission = mission.Mission! with { Goals = [goal with { CurrentValue = 1 }] } };
        Check(!Cues(mission, progress).Contains(changed), "numeric progress alone is silent");
        var completed = progress with { CurrentTick = progress.CurrentTick + 1, Mission = progress.Mission! with { Goals = [goal with { Status = MissionGoalStatus.Completed, CurrentValue = 1 }] } };
        Check(Cues(progress, completed).Contains(changed), "viewer-safe mission status changes");
        Check(!Cues(completed, completed with { CurrentTick = completed.CurrentTick + 1 }).Contains(changed), "unchanged goal silent");
        var failed = progress with { CurrentTick = progress.CurrentTick + 1, Mission = progress.Mission! with { Goals = [goal with { Status = MissionGoalStatus.Failed }] } };
        Check(Cues(progress, failed).Contains(changed), "failed objective also alerts");
        var hidden = new AttackEventSnapshot(0, 0, default, miner.Pos, 1, 1, "flak", 0, IsFromHidden: true);
        var hit = known with { CurrentTick = known.CurrentTick + 1,
            Units = known.Units.Select(u => u.Id == miner.Id ? u with { Hp = u.Hp - 1 } : u).ToArray(), RecentAttacks = [hidden] };
        Check(Cues(known, hit).SequenceEqual(new[] { minerHit }), "own miner hit has distinct cue and no hidden weapon");
        var tracker = new AttackAlertTracker(rules, 1);
        tracker.Observe(known, hit);
        Check(tracker.CurrentText(hit.CurrentTick)?.Contains("Ore Miner under attack") == true, "existing visible miner alert counterpart");
        var lost = known.Units.Single(u => u.Id == miner.Id);
        var lethal = known with { CurrentTick = known.CurrentTick + 1, Units = known.Units.Where(u => u.Id != miner.Id).ToArray(),
            RecentDestructions = [new DestructionEventSnapshot(lost.Id, 1, lost.DefId, false, lost.Pos, lost.Pos.ToTile(known.MilliPerTile), 0, default, default)] };
        Check(Cues(known, lethal).SequenceEqual(new[] { minerHit }), "known lethal miner loss also alerts");
        var enemy = lost with { Id = 9999, OwnerId = 2 };
        var enemyBefore = known with { Units = known.Units.Append(enemy).ToArray() };
        var enemyAfter = enemyBefore with { CurrentTick = known.CurrentTick + 1, Units = enemyBefore.Units.Select(u => u.Id == enemy.Id ? u with { Hp = u.Hp - 1 } : u).ToArray() };
        Check(!Cues(enemyBefore, enemyAfter).Contains(minerHit), "enemy miner damage silent");
        var foreign = player with { PlayerId = 2 };
        var foreignBefore = known with { Players = [player, foreign] };
        var foreignAfter = foreignBefore with { CurrentTick = foreignBefore.CurrentTick + 1,
            Players = [player, foreign with { IsLowPower = true, BuildingQueue = foreign.BuildingQueue with { IsReady = true, ActiveDefId = "refinery" },
                InfantryQueue = paused }] };
        Check(Cues(foreignBefore, foreignAfter).Length == 0, "foreign READY, cash and power transitions are silent");
        Check(Cues(known, hit with { ViewerPlayerId = null }).Length == 0 &&
              Cues(known with { Visibility = null }, hit).Length == 0, "invalid local view rejected");
        Check(!Cues(known, known with { CurrentTick = known.CurrentTick + 1, Units = known.Units.Where(u => u.Id != miner.Id).ToArray() }).Contains(minerHit), "removal without known destruction silent");
        foreach (var pair in new[] { (ready, 40), (cash, 30), (restored, 100), (changed, 40), (minerHit, 200),
            (SkirmishSound.BaseAttack, 160), (SkirmishSound.LowPower, 300) })
        {
            var gate = new SoundRepeatGate();
            gate.Record(pair.Item1, 0);
            Check(SoundRepeatGate.Cooldown(pair.Item1) >= pair.Item2 &&
                  !gate.CanPlay(pair.Item1, pair.Item2 - 1) && gate.CanPlay(pair.Item1, SoundRepeatGate.Cooldown(pair.Item1)),
                  "G51 minimum repeat interval " + pair.Item1);
        }
    }

    private async Task Frames(int n = 2)
    {
        for (int i = 0; i < n; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task<SimDriver> Match()
    {
        for (int i = 0; i < 180; i++)
        {
            if (GetTree().CurrentScene is SimDriver sim) { await Frames(); return sim; }
            await Frames(1);
        }
        throw new InvalidOperationException("actual match failed to open");
    }

    private async Task NewPlaybackChecks()
    {
        var audio = new SkirmishAudio();
        AddChild(audio);
        audio.SetMuted(false);
        audio.SetVolume(.65f);
        var combat = audio.GetNode<AudioStreamPlayer>("Voice0");
        var secondCombat = audio.GetNode<AudioStreamPlayer>("Voice1");
        var ui = audio.GetNode<AudioStreamPlayer>("Voice6");
        var otherUi = audio.GetNode<AudioStreamPlayer>("Voice7");
        float ordinaryDb = combat.VolumeDb;
        Check(audio.TryPlay(SkirmishSound.Rifle, 100), "combat before warning plays");
        Check(audio.TryPlay(NewCue("MinerAttack"), 100), "actual miner warning resource plays");
        Check(combat.Playing && Mathf.IsEqualApprox(combat.VolumeDb, ordinaryDb + Mathf.LinearToDb(.5f)) &&
              Mathf.IsEqualApprox(ui.VolumeDb, ordinaryDb), "existing combat ducked 6 dB, warning unchanged");
        Check(audio.TryPlay(SkirmishSound.Cannon, 100) && Mathf.IsEqualApprox(secondCombat.VolumeDb, combat.VolumeDb),
            "new combat also ducked during warning");
        Check(audio.TryPlay(NewCue("NotEnoughCash"), 100), "second warning plays");
        ui.Stop();
        audio._Process(0);
        Check(Mathf.IsEqualApprox(combat.VolumeDb, ordinaryDb + Mathf.LinearToDb(.5f)), "duck remains until last warning ends");
        otherUi.Stop();
        audio._Process(0);
        Check(Mathf.IsEqualApprox(combat.VolumeDb, ordinaryDb), "combat gain restored after last warning");
        audio.SetPaused(true);
        audio.SetPaused(false);
        foreach (var (name, seconds) in new[] { ("BuildingReady", .6), ("NotEnoughCash", .3), ("PowerRestored", .6),
            ("MissionGoalChanged", .8), ("MinerAttack", .9) })
        {
            var cue = NewCue(name);
            Check(audio.TryPlay(cue, 1000), "actual resource plays " + name);
            Check(ui.Stream is { } stream && stream.GetLength() > 0 && stream.GetLength() <= seconds,
                "actual resource within G51 length " + name);
            Check(!audio.TryPlay(cue, 1000 + SoundRepeatGate.Cooldown(cue) - 1), "actual playback rejects early repeat " + name);
            audio.SetPaused(true);
            audio.SetPaused(false);
            Check(audio.TryPlay(cue, 1000 + SoundRepeatGate.Cooldown(cue)), "actual playback permits boundary " + name);
            audio.SetPaused(true);
            audio.SetPaused(false);
        }
        audio.SetMuted(true);
        Check(audio.ActiveVoiceCount == 0 && Enum.GetValues<SkirmishSound>().All(c => !audio.TryPlay(c, 2000)),
            "mute covers every old and new cue");
        audio.SetMuted(false);
        audio.SetVolume(0);
        Check(Enum.GetValues<SkirmishSound>().All(c => !audio.TryPlay(c, 2000)), "zero volume covers every old and new cue");
        audio.SetVolume(.65f);
        audio.QueueFree();
        await Frames(30);
        Check(!IsInstanceValid(audio), "isolated playback test freed");
    }

    private async Task ExerciseMatch()
    {
        GetTree().CurrentScene = null;
        ProcessMode = ProcessModeEnum.Always;
        SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
        var sim = await Match();
        var audio = sim.Audio;
        audio.SetVolume(.65f);
        audio.SetMuted(false);
        Check(audio.TryPlay(SkirmishSound.Rifle, 100), "actual rifle resource plays");
        Check(!audio.TryPlay(SkirmishSound.Rifle, 100), "same-tick duplicate rejected");
        foreach (var s in new[] { SkirmishSound.Rocket, SkirmishSound.Cannon, SkirmishSound.Flak, SkirmishSound.Bomb, SkirmishSound.BuildingDestroyed })
            Check(audio.TryPlay(s, 100), $"actual combat resource plays: {s}");
        Check(audio.ActiveVoiceCount == 6, "six combat voices occupied");
        Check(!audio.TryPlay(SkirmishSound.Rifle, 200), "combat voice pool cannot grow");
        Check(audio.TryPlay(SkirmishSound.BaseAttack, 100) && audio.TryPlay(SkirmishSound.Order, 100), "two UI voices reserved");
        Check(audio.ActiveVoiceCount == SkirmishAudio.MaxVoices, "hard total polyphony cap");
        Check(!audio.TryPlay(SkirmishSound.LowPower, 100), "overflow UI sound dropped");
        Check(audio.TryPlay(SkirmishSound.Victory, 100), "result can displace lower priority UI");

        sim.OpenPauseMenu();
        var pause = sim.GetNode<PauseOverlay>("PauseOverlay");
        Check(GetTree().Paused && audio.IsPaused && audio.ActiveVoiceCount == 0, "real pause stops all voices");
        Check(!audio.TryPlay(SkirmishSound.Bomb, 200), "paused playback rejected");
        ((Button)pause.FindChild("Settings", true, false)!).EmitSignal(Button.SignalName.Pressed);
        Check(pause.FindChild("SettingsPage", true, false) is SettingsPage { Visible: true }, "audio settings page opened");
        var slider = (HSlider)pause.FindChild("SoundVolume", true, false)!;
        var mute = (CheckButton)pause.FindChild("MuteSound", true, false)!;
        slider.Value = 35;
        mute.ButtonPressed = true;
        Check(Mathf.IsEqualApprox(audio.Volume, .35f) && audio.Muted, "pause controls update volume and mute");
        Check(!audio.TryPlay(SkirmishSound.Cannon, 200), "mute blocks sounds");
        var saved = new ConfigFile();
        Check(saved.Load("user://settings.cfg") == Error.Ok &&
            Mathf.IsEqualApprox((float)saved.GetValue("audio", "volume").AsDouble(), .35f) &&
            saved.GetValue("audio", "muted").AsBool(), "volume and mute saved to disk");

        ((SettingsPage)pause.FindChild("SettingsPage", true, false)!).Close();
        // Real restart takes a fresh sound player reading the configuration.
        ((Button)pause.FindChild("Restart", true, false)!).EmitSignal(BaseButton.SignalName.Pressed);
        for (int i = 0; i < 180 && ReferenceEquals(GetTree().CurrentScene, sim); i++) await Frames(1);
        var restarted = await Match();
        Check(!ReferenceEquals(sim, restarted) && !GetTree().Paused, "real restart opens unpaused match");
        Check(Mathf.IsEqualApprox(restarted.Audio.Volume, .35f) && restarted.Audio.Muted, "fresh match reloads persisted audio");
        Check(!restarted.Audio.TryPlay(SkirmishSound.Order, 100), "saved mute blocks fresh playback");
        restarted.Audio.SetMuted(false);
        Check(restarted.Audio.TryPlay(SkirmishSound.UnitReady, 100), "unmute restores playback");
        restarted.OpenPauseMenu();
        Check(restarted.Audio.ActiveVoiceCount == 0, "pause stops fresh playback");
        GetTree().Paused = false;
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
        for (int i = 0; i < 180 && GetTree().CurrentScene is not StartScreen; i++) await Frames(1);
        Check(GetTree().CurrentScene is StartScreen && !IsInstanceValid(sim) && !IsInstanceValid(restarted),
            "both sound scenes released before test exits");
        // Let Godot's audio mixer retire ended playback before process shutdown.
        await Frames(30);
    }

    private async void Run()
    {
        bool write = OS.GetCmdlineUserArgs().Contains("--bb-d10-write-settings");
        bool read = OS.GetCmdlineUserArgs().Contains("--bb-d10-read-settings");
        if (write || read)
        {
            try
            {
                Check(System.Environment.GetEnvironmentVariable("BB_D10_ISOLATED_SETTINGS_TEST") == "1",
                    "separate-process settings test uses isolated app data");
                var probe = new SkirmishAudio();
                AddChild(probe);
                if (write)
                {
                    probe.SetVolume(.42f);
                    probe.SetMuted(true);
                    GD.Print("BB-D10 SETTINGS WRITE OK");
                }
                else
                {
                    Check(Mathf.IsEqualApprox(probe.Volume, .42f) && probe.Muted, "fresh process loads persisted volume and mute");
                    GD.Print("BB-D10 SETTINGS READ OK");
                }
                probe.QueueFree();
                await Frames();
                GetTree().Quit();
            }
            catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
            return;
        }

        string settingsPath = ProjectSettings.GlobalizePath("user://settings.cfg");
        byte[]? original = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
        try
        {
            SnapshotChecks();
            MissingCueChecks();
            foreach (SkirmishSound sound in Enum.GetValues<SkirmishSound>())
            {
                var gate = new SoundRepeatGate();
                Check(gate.CanPlay(sound, 0), $"{sound} initial repeat gate");
                gate.Record(sound, 0);
                Check(!gate.CanPlay(sound, SoundRepeatGate.Cooldown(sound) - 1), $"{sound} cooldown rejects repeat");
                Check(gate.CanPlay(sound, SoundRepeatGate.Cooldown(sound)), $"{sound} cooldown permits later");
            }

            // Release the completed async match exercise's local references before final cleanup.
            await NewPlaybackChecks();
            await ExerciseMatch();
            var tree = GetTree();
            var menu = tree.CurrentScene ?? throw new InvalidOperationException("Final menu missing");
            tree.CurrentScene = null;
            menu.QueueFree();
            await SmokeSceneCleanup.Finish(this);
            Check(!IsInstanceValid(menu), "final menu freed before renderer shutdown");
            GD.Print("BB-D10 AUDIO SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D10 AUDIO SMOKE FAILED: {e}");
            GetTree().Paused = false;
            GetTree().Quit(1);
        }
        finally
        {
            if (original is null) { if (File.Exists(settingsPath)) File.Delete(settingsPath); }
            else File.WriteAllBytes(settingsPath, original);
        }
    }
}
