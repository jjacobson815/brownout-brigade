using Godot;
using Rts.Core.AI;
using Rts.Core.Missions;
using Rts.Core.Rules;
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
    private RulesDatabase _rules = null!;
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
        center.AddChild(_mainPanel);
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
        options.AddChild(new Label { Text = "SKIRMISH MAP" });
        _list = new ItemList { Name = "MapList", CustomMinimumSize = new Vector2(320, 146), SizeFlagsVertical = SizeFlags.ExpandFill };
        foreach (var map in _maps) _list.AddItem($"{map.Name}  ·  {map.Width} × {map.Height}");
        options.AddChild(_list);
        options.AddChild(new Label { Text = "OPPONENT" });
        _difficulty = new OptionButton { Name = "Difficulty", CustomMinimumSize = new Vector2(0, 42) };
        foreach (string level in Difficulties) _difficulty.AddItem(char.ToUpperInvariant(level[0]) + level[1..]);
        options.AddChild(_difficulty);
        _palette = TeamPalettePreferences.Load();
        var palette = new OptionButton { Name = "TeamPalette", CustomMinimumSize = new Vector2(0, 36) };
        foreach (var choice in Enum.GetValues<TeamPalette>()) palette.AddItem(TeamPalettePreferences.Label(choice));
        palette.Select((int)_palette);
        palette.ItemSelected += index =>
        {
            _palette = (TeamPalette)index;
            TeamPalettePreferences.Save(_palette);
            UpdatePalettePreview();
        };
        options.AddChild(new Label { Text = "TEAM COLORS" });
        options.AddChild(palette);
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
        var hints = new CheckButton { Name = "Hints", Text = "Hints", ButtonPressed = HintPreferences.Load() };
        hints.Toggled += HintPreferences.Save;
        help.AddChild(controls);
        help.AddChild(fieldGuide);
        help.AddChild(hints);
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
            if (selectedMission < 0) selectedMission = 0;
            _missionList.Select(selectedMission);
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
        _difficulty.FocusNeighborBottom = palette.GetPath();
        palette.FocusNeighborTop = _difficulty.GetPath();
        palette.FocusNeighborBottom = _start.GetPath();
        _start.FocusNeighborTop = palette.GetPath();
        _start.FocusNeighborBottom = quit.GetPath();
        quit.FocusNeighborTop = _start.GetPath();

        _controls = new ControlsPage();
        AddChild(_controls);
        _fieldGuide = new FieldGuidePage(_rules);
        AddChild(_fieldGuide);
        _briefing = new MissionBriefingOverlay();
        AddChild(_briefing);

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

        _list.GrabFocus();
    }

    public override void _Input(InputEvent @event)
    {
        if (@event is not InputEventKey { Keycode: Key.Escape, Pressed: true, Echo: false }) return;
        if (_briefing is { Visible: true })
        {
            GetViewport().SetInputAsHandled();
            _briefing.Close();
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

    private void UpdateMap(long index)
    {
        var map = _maps[(int)index];
        _preview.Map = map;
        _preview.QueueRedraw();
        _description.Text = map.Description;
    }

    private void UpdateMission(long index)
    {
        var mission = _missions[(int)index];
        var map = SkirmishLaunch.ResolveMap(_maps, mission.MapId);
        // Preview shows only the public base map terrain/ore; never plots hidden mission enemy placements.
        _preview.Map = map;
        _preview.QueueRedraw();
        _description.Text = mission.Summary;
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
        if (_starting || selected.Length != 1 || _difficulty.Selected < 0) return;
        SkirmishLaunch.Select(new SkirmishChoice(_maps[selected[0]].Id, Difficulties[_difficulty.Selected]));
        OpenMatch();
    }

    private void OpenSelectedMissionBriefing()
    {
        if (_starting || _missions.Length == 0) return;
        int[] selected = _missionList.GetSelectedItems();
        if (selected.Length != 1) return;
        var mission = _missions[selected[0]];
        _briefing.Open(mission, _startMission, _mainPanel, () => LaunchMission(mission));
    }

    private void LaunchMission(MissionDefinition mission)
    {
        if (_starting) return;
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
