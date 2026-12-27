using Godot;
using Rts.Core.Missions;
using Rts.Core.Replay;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>
/// Post-match results screen and navigation. Displays per-side match stats (opponent numbers only
/// after the match ends) and the biggest fight, with Next Mission (after a campaign win), Play Again,
/// Change Map, and Quit.
/// </summary>
public partial class MatchOverlay : CanvasLayer
{
    private SimDriver _sim = null!;
    private Label _title = null!;
    private Label _durationLabel = null!;
    private Label _concessionReason = null!;
    private Label _economyLabel = null!;
    private Label _adviceLabel = null!;
    private Label _missionLossReason = null!;
    private Label _missionLossTip = null!;
    private string? _missionHint;
    private GridContainer _statsGrid = null!;
    private Label _biggestFightLabel = null!;
    private Button _nextMission = null!;
    private Button _again = null!;
    private bool _leaving;
    private Button _watch = null!;
    private Label _watchStatus = null!;
    private Task<MatchSaveSession.ReplayPlayback>? _preparing;
    private MatchSaveSession? _originalForReplay;
    private bool _resultsPopulatedForEnd;
    private bool _progressRecorded;

    public override void _Ready()
    {
        _sim = GetParent<SimDriver>();
        Layer = 10;
        Visible = false;

        var dim = new ColorRect { Color = new Color(0f, 0f, 0f, 0.72f), MouseFilter = Control.MouseFilterEnum.Stop };
        dim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(dim);

        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        dim.AddChild(center);

        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#1c2a30"),
            BorderColor = new Color("#68848b"),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            ContentMarginLeft = 32,
            ContentMarginRight = 32,
            ContentMarginTop = 14,
            ContentMarginBottom = 14
        });
        TextSizePreferences.AddScrollablePanel(center, panel, new Vector2(800, 680));

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 5);
        panel.AddChild(column);

        _title = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _title.AddThemeFontSizeOverride("font_size", 38);
        column.AddChild(_title);

        _durationLabel = new Label { Name = "MatchDuration", HorizontalAlignment = HorizontalAlignment.Center };
        _durationLabel.AddThemeFontSizeOverride("font_size", 16);
        _durationLabel.Modulate = new Color(0.78f, 0.88f, 0.92f);
        column.AddChild(_durationLabel);

        _concessionReason = new Label { Name = "ConcessionReason", Text = "The opponent surrendered.",
            HorizontalAlignment = HorizontalAlignment.Center, Visible = false };
        column.AddChild(_concessionReason);

        _missionLossReason = new Label
        {
            Name = "MissionLossReason", Visible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(460, 0)
        };
        _missionLossReason.AddThemeFontSizeOverride("font_size", 17);
        _missionLossReason.Modulate = new Color(1f, 0.77f, 0.69f);
        column.AddChild(_missionLossReason);

        _missionLossTip = new Label
        {
            Name = "MissionLossTip", Visible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(460, 0)
        };
        _missionLossTip.AddThemeFontSizeOverride("font_size", 15);
        _missionLossTip.Modulate = new Color(0.82f, 0.91f, 0.94f);
        column.AddChild(_missionLossTip);

        _statsGrid = new GridContainer { Columns = 3 };
        _statsGrid.AddThemeConstantOverride("h_separation", 28);
        _statsGrid.AddThemeConstantOverride("v_separation", 3);
        column.AddChild(_statsGrid);

        _biggestFightLabel = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(460, 0)
        };
        _biggestFightLabel.AddThemeFontSizeOverride("font_size", 15);
        _biggestFightLabel.Modulate = new Color(0.95f, 0.85f, 0.45f);
        column.AddChild(_biggestFightLabel);

        _economyLabel = new Label { Name = "MatchEconomy", HorizontalAlignment = HorizontalAlignment.Center };
        _economyLabel.AddThemeFontSizeOverride("font_size", 16);
        column.AddChild(_economyLabel);
        _adviceLabel = new Label { Name = "MatchAdvice", Visible = false,
            HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(460, 0) };
        _adviceLabel.AddThemeFontSizeOverride("font_size", 15);
        _adviceLabel.Modulate = new Color(0.82f, 0.91f, 0.94f);
        column.AddChild(_adviceLabel);

        var watchRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        _watch = new Button { Name = "WatchReplay", Text = "Watch replay", CustomMinimumSize = new Vector2(200, 46), Visible = false };
        watchRow.AddChild(_watch);
        column.AddChild(watchRow);
        _watch.Pressed += BeginWatch;
        _watchStatus = new Label { Name = "WatchReplayStatus", AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Center, Visible = false };
        column.AddChild(_watchStatus);

        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 12);
        column.AddChild(buttons);

        bool isMission = _sim.MatchChoice.MissionId is not null;
        _nextMission = new Button { Name = "NextMission", Text = "Next mission", CustomMinimumSize = new Vector2(150, 46), Visible = false };
        _again = new Button { Name = "PlayAgain", Text = "Play again", CustomMinimumSize = new Vector2(150, 46) };
        var change = new Button { Name = "ChangeMap", Text = isMission ? "Mission select" : "Change map", CustomMinimumSize = new Vector2(150, 46) };
        var quit = new Button { Name = "Quit", Text = "Quit", CustomMinimumSize = new Vector2(130, 46) };
        buttons.AddChild(_nextMission);
        buttons.AddChild(_again);
        buttons.AddChild(change);
        buttons.AddChild(quit);

        _nextMission.Pressed += OpenNextMission;
        _again.Pressed += () => Leave(SkirmishLaunch.MatchScene);
        change.Pressed += () => Leave(SkirmishLaunch.MenuScene);
        quit.Pressed += () =>
        {
            if (_leaving) return;
            _leaving = true;
            GetTree().Quit();
        };
    }

    private void BeginWatch()
    {
        if (_leaving || _preparing is not null || _sim.CurrentSnapshot.Match.Phase != MatchPhase.Ended) return;
        try
        {
            // Capture only managed state here. The completed original no
            // longer advances; the worker never calls Godot or touches files.
            var original = _sim.CompletedSessionForReplay();
            _originalForReplay = original;
            _watch.Disabled = true;
            _watchStatus.Text = "Preparing replay…";
            _watchStatus.Show();
            _preparing = Task.Run(original.WatchCompletedMatch);
        }
        catch (ReplayValidationException)
        {
            ShowWatchFailure();
        }
    }

    private void ShowWatchFailure()
    {
        _watch.Disabled = false;
        _watchStatus.Text = "Could not prepare this replay. Your result is still available.";
        _watchStatus.Show();
    }

    private void PollWatch()
    {
        if (_leaving || _preparing is not { IsCompleted: true } task) return;
        _preparing = null;
        try
        {
            var playback = task.GetAwaiter().GetResult();
            SkirmishLaunch.SelectReplay(playback, _originalForReplay!, _sim.MatchChoice);
            _leaving = true;
            SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
        }
        catch (ReplayValidationException)
        {
            ShowWatchFailure();
        }
    }

    public override void _ExitTree()
    {
        // The worker owns only managed recording data, even if the user
        // navigates away before preparation completes. Observe any fault.
        if (_preparing is { } task)
            _ = task.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
    }

    private void OpenNextMission()
    {
        if (_leaving || _sim.NextMission is not { } next) return;
        _leaving = true;
        SkirmishLaunch.Select(new SkirmishChoice(next.MapId, next.Difficulty, Seed: null, MissionId: next.Id, OpenBriefing: true));
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
    }

    private void Leave(string scene)
    {
        if (_leaving) return;
        _leaving = true;
        SkirmishLaunch.Select(_sim.MatchChoice);
        SkirmishLaunch.ChangeScene(GetTree(), scene);
    }

    public override void _Process(double delta)
    {
        PollWatch();
        if (_leaving) return;
        var snap = _sim.CurrentSnapshot;
        bool ended = snap.Match.Phase == MatchPhase.Ended;
        bool localDefeated = snap.GetPlayer(SimDriver.LocalPlayerId)?.IsDefeated ?? false;
        bool show = ended || localDefeated;
        bool becomingVisible = show && !Visible;
        Visible = show;
        if (!Visible) return;

        bool won = ended && snap.Match.WinnerPlayerId == SimDriver.LocalPlayerId;
        (_title.Text, _title.Modulate) = (ended, snap.Match.WinnerPlayerId) switch
        {
            (true, SimDriver.LocalPlayerId) => ("VICTORY", new Color(0.35f, 1f, 0.45f)),
            (true, null) when snap.Players.Count(p => p.IsDefeated) > 1 => ("DRAW", new Color(0.95f, 0.85f, 0.35f)),
            _ => ("DEFEAT", new Color(1f, 0.3f, 0.3f))
        };

        if (won && !_sim.IsReturningResult && !_progressRecorded && snap.Mission is { } finishedMission)
        {
            _progressRecorded = true;
            MissionProgress.MarkCompleted(finishedMission.MissionId);
        }

        _nextMission.Visible = won && _sim.NextMission is not null;
        _watch.Visible = ended;

        if (becomingVisible || (ended && !_resultsPopulatedForEnd))
        {
            PopulateResults(snap);
            _resultsPopulatedForEnd = ended;
        }

        if (becomingVisible)
        {
            _sim.GetNode<OrthoCamera>("Camera3D").SetProcess(false);
            _sim.GetNode<OrthoCamera>("Camera3D").SetProcessUnhandledInput(false);
            _sim.GetNode<BoxSelector>("BoxSelector").SetProcess(false);
            _sim.GetNode<BoxSelector>("BoxSelector").SetProcessUnhandledInput(false);
            Input.MouseMode = Input.MouseModeEnum.Visible;
            MouseCursors.Show(PlayfieldCursor.Arrow);
            if (_nextMission.Visible)
            {
                _nextMission.GrabFocus();
            }
            else
            {
                _again.GrabFocus();
            }
        }
    }

    private void PopulateResults(SimSnapshot snap)
    {
        int tickRate = System.Math.Max(1, _sim.Rules.Sim.TickRateHz);
        int endTick = snap.Match.EndedAtTick ?? snap.CurrentTick;
        _durationLabel.Text = $"Match time {FormatTicks(endTick, tickRate)}";
        if (snap.Match.Phase == MatchPhase.Ended)
        {
            // PopulateResults is evaluated once per terminal result. A returned
            // result may read the best but can never write one.
            var best = BestMatchTimes.Observe(_sim.MatchChoice, endTick,
                snap.Match.WinnerPlayerId == SimDriver.LocalPlayerId &&
                !_sim.IsReturningResult && !_sim.IsWatchingReplay);
            _durationLabel.Text += best.Ticks is int ticks
                ? best.NewBest ? $"  |  New best time {FormatTicks(ticks, tickRate)}"
                    : $"  |  Best {FormatTicks(ticks, tickRate)}"
                : "  |  Best —";
        }
        _concessionReason.Visible = snap.Match.ConcededPlayerId is not null && snap.Match.WinnerPlayerId == SimDriver.LocalPlayerId;
        PopulateMissionLoss(snap);

        foreach (Node child in _statsGrid.GetChildren())
        {
            _statsGrid.RemoveChild(child);
            child.QueueFree();
        }

        MatchStatsReport report = _sim.GetMatchResults();
        PlayerMatchStats? you = report.GetPlayer(SimDriver.LocalPlayerId);
        PlayerMatchStats? enemy = report.MatchEnded
            ? report.Players.FirstOrDefault(p => p.PlayerId != SimDriver.LocalPlayerId)
            : null;

        _economyLabel.Text = $"Average unspent cash: ${Number(you?.AverageUnspentCash ?? 0)}   |   Low-power time: {FormatTicks(you?.LowPowerTicks ?? 0, tickRate)}";
        _adviceLabel.Text = you is null ? string.Empty : MatchEconomyAdvice.For(you, tickRate) ?? string.Empty;
        _adviceLabel.Visible = _adviceLabel.Text.Length > 0;

        _statsGrid.Columns = enemy is not null ? 3 : 2;
        AddCell("", true, HorizontalAlignment.Left);
        AddCell("You", true, HorizontalAlignment.Right);
        if (enemy is not null)
        {
            AddCell("Opponent", true, HorizontalAlignment.Right);
        }

        AddRow("Units built", you?.UnitsBuilt ?? 0, enemy?.UnitsBuilt);
        AddRow("Units lost", you?.UnitsLost ?? 0, enemy?.UnitsLost);
        AddRow("Buildings built", you?.BuildingsBuilt ?? 0, enemy?.BuildingsBuilt);
        AddRow("Buildings lost", you?.BuildingsLost ?? 0, enemy?.BuildingsLost);
        AddRow("Credits from ore", you?.OreCreditsGathered ?? 0, enemy?.OreCreditsGathered);

        if (report.MatchEnded && report.BiggestFight is { } fight)
        {
            _biggestFightLabel.Text =
                $"Biggest fight: {fight.TotalLosses} lost, worth {Number(fight.TotalCreditValueLost)} credits, at {FormatTicks(fight.StartTick, tickRate)}";
        }
        else if (report.MatchEnded)
        {
            _biggestFightLabel.Text = "No units or buildings were destroyed.";
        }
        else
        {
            _biggestFightLabel.Text = "Your opponent's numbers appear when the match ends.";
        }
    }

    private void PopulateMissionLoss(SimSnapshot snap)
    {
        var mission = snap.Mission;
        bool lost = mission is not null && snap.Match.WinnerPlayerId != SimDriver.LocalPlayerId;
        _missionLossReason.Visible = lost;
        _missionLossTip.Visible = lost;
        _again.Text = lost ? "Retry mission" : "Play again";
        if (!lost || mission is null) return;

        // Only explicitly failed goal snapshots justify a failed-goal statement.
        // Pending win goals are not evidence of why a player lost.
        var failed = mission.Goals.Where(goal =>
            goal.Role == MissionGoalRole.Fail && goal.Status == MissionGoalStatus.Failed).ToArray();
        _missionLossReason.Text = failed.Length > 0
            ? string.Join("\n", failed.Select(goal => "Failed goal: " + goal.Description))
            : snap.GetPlayer(SimDriver.LocalPlayerId)?.IsDefeated == true &&
              !snap.Buildings.Any(b => b.OwnerId == SimDriver.LocalPlayerId)
                ? "All of your buildings were lost."
                : "The mission ended before all objectives were completed.";

        // Results are populated only when the overlay opens or the match ends.
        // Reuse the validated, existing mission hint; do not add Core state or
        // do file work in the per-frame path.
        if (_missionHint is null)
        {
            string data = SkirmishLaunch.DataDirectory();
            var maps = SkirmishLaunch.LoadMaps(data, _sim.Rules);
            var missions = SkirmishLaunch.LoadMissions(data, _sim.Rules, maps);
            _missionHint = SkirmishLaunch.ResolveMission(missions, mission.MissionId).Hint;
        }
        _missionLossTip.Text = "Tip: " + _missionHint;
    }

    private void AddRow(string metric, int yourValue, int? opponentValue)
    {
        AddCell(metric, false, HorizontalAlignment.Left);
        AddCell(Number(yourValue), false, HorizontalAlignment.Right);
        if (opponentValue.HasValue)
        {
            AddCell(Number(opponentValue.Value), false, HorizontalAlignment.Right);
        }
    }

    private void AddCell(string text, bool header, HorizontalAlignment align)
    {
        var label = new Label
        {
            Text = text,
            HorizontalAlignment = align,
            CustomMinimumSize = new Vector2(align == HorizontalAlignment.Left ? 190 : 110, 0)
        };
        label.AddThemeFontSizeOverride("font_size", header ? 17 : 16);
        if (header)
        {
            label.Modulate = new Color(0.65f, 0.86f, 0.92f);
        }
        _statsGrid.AddChild(label);
        TextSizePreferences.ApplyTree(label);
    }

    private static string Number(int value) => value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    private static string FormatTicks(int ticks, int tickRateHz)
    {
        int totalSeconds = System.Math.Max(0, ticks) / tickRateHz;
        int minutes = totalSeconds / 60;
        int seconds = totalSeconds % 60;
        return $"{minutes:D2}:{seconds:D2}";
    }
}
