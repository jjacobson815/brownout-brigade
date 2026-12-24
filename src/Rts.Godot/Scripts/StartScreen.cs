using Godot;
using Rts.Core.AI;
using Rts.Core.Rules;
using Rts.Core.World;

namespace Rts.GodotApp;

public partial class StartScreen : Control
{
    private static readonly string[] Difficulties = ["easy", "normal", "brutal"];
    private MapDefinition[] _maps = [];
    private ItemList _list = null!;
    private OptionButton _difficulty = null!;
    private Label _description = null!;
    private MapPreview _preview = null!;
    private Button _start = null!;
    private bool _starting;
    private ControlsPage _controls = null!;

    public override void _Ready()
    {
        Input.MouseMode = Input.MouseModeEnum.Visible;
        MouseCursors.Show(PlayfieldCursor.Arrow);
        try
        {
            string data = SkirmishLaunch.DataDirectory();
            _maps = SkirmishLaunch.LoadMaps(data, RulesDatabase.LoadFromFile(Path.Combine(data, "rules.json")));
            var ai = AiDatabase.LoadFromFile(Path.Combine(data, "ai.json"));
            foreach (string level in Difficulties) ai.GetProfile(level);
            var cli = SkirmishLaunch.Choice is null ? SkirmishLaunch.ParseArguments(OS.GetCmdlineUserArgs()) : null;
            if (cli is not null)
            {
                SkirmishLaunch.ResolveMap(_maps, cli.MapId);
                ai.GetProfile(cli.Difficulty);
                SkirmishLaunch.Select(cli);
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
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(860, 530) };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#1c2a30"), BorderColor = new Color("#68848b"),
            BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            ContentMarginLeft = 32, ContentMarginRight = 32, ContentMarginTop = 24, ContentMarginBottom = 24
        });
        center.AddChild(panel);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 14);
        panel.AddChild(column);
        var title = new Label { Text = "BROWNOUT BRIGADE", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 36);
        title.AddThemeColorOverride("font_color", new Color("#e4f2e9"));
        column.AddChild(title);
        column.AddChild(new Label { Text = "SKIRMISH   /   Choose your battlefield", HorizontalAlignment = HorizontalAlignment.Center });
        var row = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 24);
        column.AddChild(row);
        var options = new VBoxContainer { CustomMinimumSize = new Vector2(320, 0) };
        options.AddThemeConstantOverride("separation", 10);
        row.AddChild(options);
        options.AddChild(new Label { Text = "MAP" });
        _list = new ItemList { Name = "MapList", CustomMinimumSize = new Vector2(320, 156), SizeFlagsVertical = SizeFlags.ExpandFill };
        foreach (var map in _maps) _list.AddItem($"{map.Name}  ·  {map.Width} × {map.Height}");
        options.AddChild(_list);
        options.AddChild(new Label { Text = "OPPONENT" });
        _difficulty = new OptionButton { Name = "Difficulty", CustomMinimumSize = new Vector2(0, 42) };
        foreach (string level in Difficulties) _difficulty.AddItem(char.ToUpperInvariant(level[0]) + level[1..]);
        options.AddChild(_difficulty);
        _start = new Button { Name = "StartMatch", Text = "START MATCH", CustomMinimumSize = new Vector2(0, 48) };
        options.AddChild(_start);
        var quit = new Button { Name = "Quit", Text = "QUIT TO DESKTOP", CustomMinimumSize = new Vector2(0, 42) };
        quit.Pressed += () => GetTree().Quit();
        options.AddChild(quit);
        var help = new HBoxContainer();
        var controls = new Button { Name = "Controls", Text = "Controls", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        controls.Pressed += () => _controls.Open(controls, panel);
        var hints = new CheckButton { Name = "Hints", Text = "Hints", ButtonPressed = HintPreferences.Load() };
        hints.Toggled += HintPreferences.Save;
        help.AddChild(controls);
        help.AddChild(hints);
        options.AddChild(help);
        var details = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        details.AddThemeConstantOverride("separation", 8);
        row.AddChild(details);
        _preview = new MapPreview { Name = "MapPreview", CustomMinimumSize = new Vector2(300, 300), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        details.AddChild(_preview);
        _description = new Label { Name = "Description", AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(380, 62) };
        details.AddChild(_description);
        details.AddChild(new Label { Text = "Blue / you    Red / opponent    Gold / ore    Grey / terrain" });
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
        UpdateMap(selected);
        _controls = new ControlsPage();
        AddChild(_controls);
        _list.GrabFocus();
    }

    public override void _Input(InputEvent @event)
    {
        if (_controls is { Visible: true } && @event is InputEventKey { Keycode: Key.Escape, Pressed: true, Echo: false })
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

    private void StartSelected()
    {
        int[] selected = _list.GetSelectedItems();
        if (_starting || selected.Length != 1 || _difficulty.Selected < 0) return;
        SkirmishLaunch.Select(new SkirmishChoice(_maps[selected[0]].Id, Difficulties[_difficulty.Selected]));
        OpenMatch();
    }

    private void OpenMatch()
    {
        if (_starting) return;
        _starting = true;
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
    }
}
