using Godot;
using Rts.Core.AI;
using Rts.Core.Missions;
using Rts.Core.Rules;
using Rts.Core.Replay;
using Rts.Core.World;

namespace Rts.GodotApp;

public partial class StartScreen : Control
{
    private static readonly string[] Difficulties = ["easy", "normal", "brutal"];
    private MapDefinition[] _maps = [];
    private MissionDefinition[] _missions = [];
    private PanelContainer _mainPanel = null!;
    private ItemList _list = null!;
    private ItemList _missionList = null!;
    private OptionButton _difficulty = null!;
    private Label _description = null!;
    private MapPreview _preview = null!;
    private Label _paletteLegend = null!;
    private TeamPalette _palette = TeamPalette.Standard;
    private Button _start = null!;
    private Button _startMission = null!;
    private bool _starting;
    private Button _continue = null!;
    private Label _savedInfo = null!;
    private MatchSaveDialog _saveDialog = null!;
    private Task<(string Text, bool Available)>? _inspection;
    private Task<MatchSaveSession>? _restore;
    private CancellationTokenSource? _restoreCancellation;
    private RestoreReporter? _restoreProgress;

    // Only managed data crosses the worker boundary. All Godot calls remain on the drawing thread.
    private sealed class RestoreReporter : IProgress<MatchSaveSession.RestoreProgress>
    {
        private int _percent;
        public int Percent => Volatile.Read(ref _percent);
        public void Report(MatchSaveSession.RestoreProgress value) =>
            Volatile.Write(ref _percent, value.TotalTicks == 0 ? 100 :
                (int)(100L * value.CompletedTicks / value.TotalTicks));
    }
    private RulesDatabase _rules = null!;
    private SettingsPage _settings = null!;
    private ControlsPage _controls = null!;
    private FieldGuidePage _fieldGuide = null!;
    private MissionBriefingOverlay _briefing = null!;

    public override void _Ready()
    {
        Input.MouseMode = Input.MouseModeEnum.Visible;
        MouseCursors.Show(PlayfieldCursor.Arrow);
        try
        {
            string data = SkirmishLaunch.DataDirectory();
            _rules = RulesDatabase.LoadFromFile(Path.Combine(data, "rules.json"));
            _maps = SkirmishLaunch.LoadMaps(data, _rules);
            _missions = SkirmishLaunch.LoadMissions(data, _rules, _maps);
            var ai = AiDatabase.LoadFromFile(Path.Combine(data, "ai.json"));
            foreach (string level in Difficulties) ai.GetProfile(level);
            var cli = SkirmishLaunch.Choice is null ? SkirmishLaunch.ParseArguments(OS.GetCmdlineUserArgs()) : null;
            if (cli is not null)
            {
                if (cli.MissionId is { } missionId)
                {
                    var mission = SkirmishLaunch.ResolveMission(_missions, missionId);
                    SkirmishLaunch.ResolveMap(_maps, mission.MapId);
                    SkirmishLaunch.Select(cli with { MapId = mission.MapId, Difficulty = mission.Difficulty });
                }
                else
                {
                    SkirmishLaunch.ResolveMap(_maps, cli.MapId);
                    ai.GetProfile(cli.Difficulty);
                    SkirmishLaunch.Select(cli);
                }
                CallDeferred(nameof(OpenMatch));
                return;
            }
            BuildMenu();
            TextSizePreferences.ApplyTree(this);
        }
        catch (Exception e)
        {
            GD.PushError($"Skirmish setup failed: {e.Message}");
            GetTree().Quit(2);
        }
    }

    private void BuildMenu()
    {
        var background = new ColorRect { Color = new Color("#10181d"), MouseFilter = MouseFilterEnum.Ignore };
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(background);
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(center);
        _mainPanel = new PanelContainer { CustomMinimumSize = new Vector2(880, 580) };
        _mainPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#1c2a30"), BorderColor = new Color("#68848b"),
            BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            ContentMarginLeft = 32, ContentMarginRight = 32, ContentMarginTop = 24, ContentMarginBottom = 24
        });
        TextSizePreferences.AddScrollablePanel(center, _mainPanel, new Vector2(920, 650));
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 12);
        _mainPanel.AddChild(column);
        var title = new Label { Text = "BROWNOUT BRIGADE", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 36);
        title.AddThemeColorOverride("font_color", new Color("#e4f2e9"));
        column.AddChild(title);
        column.AddChild(new Label { Text = "SKIRMISH & MISSIONS   /   Choose your battlefield", HorizontalAlignment = HorizontalAlignment.Center });
        var row = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 24);
        column.AddChild(row);

        var options = new VBoxContainer { CustomMinimumSize = new Vector2(320, 0) };
        options.AddThemeConstantOverride("separation", 10);
        row.AddChild(options);
        _continue = new Button { Name = "ContinueMatch", Text = "Continue", CustomMinimumSize = new Vector2(0, 42),
            Visible = File.Exists(MatchSaveSlot.Path), Disabled = true };
        _savedInfo = new Label { Name = "SavedMatchInfo", Text = "Checking saved match…",
            AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = _continue.Visible };
        options.AddChild(_continue);
        options.AddChild(_savedInfo);
        _continue.Pressed += ContinueSaved;
        options.AddChild(new Label { Text = "SKIRMISH MAP" });
        _list = new ItemList { Name = "MapList", CustomMinimumSize = new Vector2(320, 146), SizeFlagsVertical = SizeFlags.ExpandFill };
        foreach (var map in _maps) _list.AddItem($"{map.Name}  ·  {map.Width} × {map.Height}");
        options.AddChild(_list);
        options.AddChild(new Label { Text = "OPPONENT" });
        _difficulty = new OptionButton { Name = "Difficulty", CustomMinimumSize = new Vector2(0, 42) };
        foreach (string level in Difficulties) _difficulty.AddItem(char.ToUpperInvariant(level[0]) + level[1..]);
        options.AddChild(_difficulty);
        _palette = TeamPalettePreferences.Load();
        _start = new Button { Name = "StartMatch", Text = "START MATCH", CustomMinimumSize = new Vector2(0, 46) };
        options.AddChild(_start);
        var quit = new Button { Name = "Quit", Text = "QUIT TO DESKTOP", CustomMinimumSize = new Vector2(0, 42) };
        quit.Pressed += () => GetTree().Quit();
        options.AddChild(quit);
        var help = new HBoxContainer();
        var controls = new Button { Name = "Controls", Text = "Controls", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        controls.Pressed += () => _controls.Open(controls, _mainPanel);
        var fieldGuide = new Button { Name = "FieldGuide", Text = "Field Guide", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        fieldGuide.Pressed += () => _fieldGuide.Open(fieldGuide, _mainPanel);
        var settings = new Button { Name = "Settings", Text = "Settings", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        settings.Pressed += () => _settings.Open(settings, _mainPanel);
        help.AddChild(controls);
        help.AddChild(fieldGuide);
        help.AddChild(settings);
        options.AddChild(help);

        var details = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        details.AddThemeConstantOverride("separation", 8);
        row.AddChild(details);
        _preview = new MapPreview { Name = "MapPreview", CustomMinimumSize = new Vector2(280, 210), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        details.AddChild(_preview);
        _description = new Label { Name = "Description", AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(380, 48) };
        details.AddChild(_description);
        _paletteLegend = new Label { Name = "TeamPaletteLegend", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        details.AddChild(_paletteLegend);
        UpdatePalettePreview();

        var completedMissions = MissionProgress.Load();
        if (_missions.Length > 0)
        {
            details.AddChild(new Label { Text = $"MISSIONS  ({completedMissions.Count(id => _missions.Any(m => m.Id == id))}/{_missions.Length} completed)" });
            _missionList = new ItemList { Name = "MissionList", CustomMinimumSize = new Vector2(380, 124) };
            foreach (var mission in _missions)
            {
                string label = completedMissions.Contains(mission.Id) ? $"{mission.Name}  [Done]" : mission.Name;
                _missionList.AddItem(label);
            }
            details.AddChild(_missionList);

            _startMission = new Button { Name = "StartMission", Text = "MISSION BRIEFING", CustomMinimumSize = new Vector2(0, 40) };
            details.AddChild(_startMission);

            int selectedMission = Array.FindIndex(_missions, m => m.Id == SkirmishLaunch.Choice?.MissionId);
            if (selectedMission >= 0) _missionList.Select(selectedMission);
            _missionList.ItemSelected += UpdateMission;
            _missionList.ItemActivated += _ => OpenSelectedMissionBriefing();
            _startMission.Pressed += OpenSelectedMissionBriefing;
        }

        column.AddChild(new Label { Text = "Tab / arrows to choose   ·   Enter to confirm", HorizontalAlignment = HorizontalAlignment.Center });
        int selected = Array.FindIndex(_maps, m => m.Id == (SkirmishLaunch.Choice?.MapId ?? "switchyard"));
        if (selected < 0) selected = 0;
        _list.Select(selected);
        int difficulty = Array.IndexOf(Difficulties, SkirmishLaunch.Choice?.Difficulty ?? "normal");
        _difficulty.Select(difficulty < 0 ? 1 : difficulty);
        _list.ItemSelected += UpdateMap;
        _start.Pressed += StartSelected;
        _list.FocusNeighborBottom = _difficulty.GetPath();
        _difficulty.FocusNeighborTop = _list.GetPath();
        _difficulty.FocusNeighborBottom = _start.GetPath();
        _start.FocusNeighborTop = _difficulty.GetPath();
        _start.FocusNeighborBottom = quit.GetPath();
        quit.FocusNeighborTop = _start.GetPath();
        if (_continue.Visible)
        {
            _list.FocusNeighborTop = _continue.GetPath();
            _continue.FocusNeighborBottom = _list.GetPath();
        }

        _settings = new SettingsPage(palette => { _palette = palette; UpdatePalettePreview(); });
        AddChild(_settings);
        _controls = new ControlsPage();
        AddChild(_controls);
        _fieldGuide = new FieldGuidePage(_rules);
        AddChild(_fieldGuide);
        _briefing = new MissionBriefingOverlay();
        AddChild(_briefing);
        _saveDialog = new MatchSaveDialog();
        AddChild(_saveDialog);
        if (_continue.Visible)
        {
            string path = MatchSaveSlot.Path;
            string data = SkirmishLaunch.DataDirectory();
            _inspection = Task.Run(() =>
            {
                try
                {
                    var info = MatchSaveSession.Inspect(path, data);
                    int seconds = info.TotalTicks / info.TickRateHz;
                    return ($"{info.ScenarioName} · {char.ToUpperInvariant(info.Difficulty[0]) + info.Difficulty[1..]} · {seconds / 60:D2}:{seconds % 60:D2} elapsed\nSaved {File.GetLastWriteTime(path):g}", true);
                }
                catch (Exception)
                {
                    return ("Saved match could not be checked.", File.Exists(path));
                }
            });
        }

        if (SkirmishLaunch.Choice?.MissionId is { } lastMissionId && _missions.Length > 0)
        {
            int idx = Array.FindIndex(_missions, m => m.Id == lastMissionId);
            if (idx >= 0)
            {
                UpdateMission(idx);
                if (SkirmishLaunch.Choice.OpenBriefing)
                {
                    SkirmishLaunch.Select(SkirmishLaunch.Choice with { OpenBriefing = false });
                    var mission = _missions[idx];
                    _briefing.Open(mission, _startMission, _mainPanel, () => LaunchMission(mission));
                    return;
                }
            }
            else
            {
                UpdateMap(selected);
            }
        }
        else
        {
            UpdateMap(selected);
        }

        if (_missionList is not null && _missionList.GetSelectedItems().Length == 1) _missionList.GrabFocus();
        else _list.GrabFocus();
    }

    public override void _Input(InputEvent @event)
    {
        if (@event is not InputEventKey { Keycode: Key.Escape, Pressed: true, Echo: false }) return;
        if (_saveDialog is { Visible: true })
        {
            GetViewport().SetInputAsHandled();
            _saveDialog.Cancel();
        }
        else if (_briefing is { Visible: true })
        {
            GetViewport().SetInputAsHandled();
            _briefing.Close();
        }
        else if (_settings is { Visible: true })
        {
            GetViewport().SetInputAsHandled();
            _settings.Close();
        }
        else if (_fieldGuide is { Visible: true })
        {
            GetViewport().SetInputAsHandled();
            _fieldGuide.Close();
        }
        else if (_controls is { Visible: true })
        {
            GetViewport().SetInputAsHandled();
            _controls.Close();
        }
    }

    public override void _Process(double delta)
    {
        if (_inspection is { IsCompleted: true })
        {
            var result = _inspection.GetAwaiter().GetResult();
            _inspection = null;
            _savedInfo.Text = result.Text;
            _continue.Visible = _savedInfo.Visible = result.Available;
            _continue.Disabled = !result.Available;
            if (!result.Available) _list.FocusNeighborTop = new NodePath("");
        }
        if (_restore is null) return;
        _saveDialog.UpdateProgress(_restoreProgress!.Percent);
        if (!_restore.IsCompleted) return;
        var finished = _restore;
        _restore = null;
        bool canceled = _restoreCancellation!.IsCancellationRequested;
        _restoreCancellation.Dispose();
        _restoreCancellation = null;
        _restoreProgress = null;
        try
        {
            var session = finished.GetAwaiter().GetResult();
            if (canceled) { BackToMenu(); return; }
            SkirmishLaunch.SelectRestored(session);
            OpenMatch();
        }
        catch (OperationCanceledException) { BackToMenu(); }
        catch (Exception error)
        {
            if (canceled) { BackToMenu(); return; }
            _saveDialog.Open(MatchSaveSlot.FailureText(error), "Start new match",
                () =>
                {
                    BackToMenu();
                    if (_missionList is not null && _missionList.GetSelectedItems().Length == 1) OpenSelectedMissionBriefing();
                    else StartSelected();
                }, "Back to menu", BackToMenu);
        }
    }

    private void ContinueSaved()
    {
        if (_starting || _restore is not null || _continue.Disabled) return;
        _mainPanel.Hide();
        _saveDialog.Open("Loading saved match…", null, null, "Cancel", () =>
        {
            _restoreCancellation?.Cancel();
            _saveDialog.Canceling();
        }, loading: true);
        string path = MatchSaveSlot.Path;
        string data = SkirmishLaunch.DataDirectory();
        var cancellation = _restoreCancellation = new CancellationTokenSource();
        var reporter = _restoreProgress = new RestoreReporter();
        _restore = Task.Run(() => MatchSaveSession.Restore(path, data, cancellation.Token, reporter));
    }

    private void BackToMenu()
    {
        _saveDialog.Close();
        _mainPanel.Show();
        _continue.GrabFocus();
    }

    public override void _ExitTree()
    {
        if (_restoreCancellation is { } cancellation && _restore is { } restore)
        {
            cancellation.Cancel();
            _ = restore.ContinueWith(task =>
            {
                _ = task.Exception;
                cancellation.Dispose();
            }, TaskScheduler.Default);
        }
    }

    private void UpdateMap(long index)
    {
        var map = _maps[(int)index];
        _missionList?.DeselectAll();
        _start.Disabled = false;
        _difficulty.Disabled = false;
        if (_startMission is not null) _startMission.Disabled = true;
        _preview.Map = map;
        _preview.QueueRedraw();
        _description.Text = map.Description;
    }

    private void UpdateMission(long index)
    {
        var mission = _missions[(int)index];
        _list.DeselectAll();
        _start.Disabled = true;
        _difficulty.Disabled = true;
        _startMission.Disabled = false;
        var map = SkirmishLaunch.ResolveMap(_maps, mission.MapId);
        // Preview shows only the public base map terrain/ore; never plots hidden mission enemy placements.
        _preview.Map = map;
        _preview.QueueRedraw();
        // Shipped summaries already express the duration in minutes. Hide the
        // redundant engine tick count without changing mission data or rules.
        _description.Text = System.Text.RegularExpressions.Regex.Replace(mission.Summary,
            @"\s+\([\d,]+\s+ticks?\)", "");
    }

    private void UpdatePalettePreview()
    {
        _preview.Palette = _palette;
        _preview.QueueRedraw();
        _paletteLegend.Text = $"{TeamPalettePreferences.OwnName(_palette)} / you (circle) · {TeamPalettePreferences.OpponentName(_palette)} / opponent (diamond)\nGold / ore · Grey / terrain";
    }

    private void StartSelected()
    {
        int[] selected = _list.GetSelectedItems();
        if (_starting || _saveDialog.Visible || selected.Length != 1 || _difficulty.Selected < 0) return;
        SkirmishLaunch.Select(new SkirmishChoice(_maps[selected[0]].Id, Difficulties[_difficulty.Selected]));
        OpenMatch();
    }

    private void OpenSelectedMissionBriefing()
    {
        if (_starting || _saveDialog.Visible || _missions.Length == 0) return;
        int[] selected = _missionList.GetSelectedItems();
        if (selected.Length != 1) return;
        var mission = _missions[selected[0]];
        _briefing.Open(mission, _startMission, _mainPanel, () => LaunchMission(mission));
    }

    private void LaunchMission(MissionDefinition mission)
    {
        if (_starting || _saveDialog.Visible) return;
        SkirmishLaunch.Select(new SkirmishChoice(mission.MapId, mission.Difficulty, Seed: null, MissionId: mission.Id));
        OpenMatch();
    }

    private void OpenMatch()
    {
        if (_starting) return;
        _starting = true;
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
    }
}
