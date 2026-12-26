using Godot;

namespace Rts.GodotApp;

/// <summary>Shared, scrollable reference for both menus. Matches README's Controls & Gameplay Flow table.</summary>
public partial class ControlsPage : Control
{
    internal static readonly (string Input, string Action)[] Rows =
    [
        ("Arrow keys / screen edges / middle-drag", "Pan the camera (narrow screen-edge strip)"),
        ("WASD (no units selected)", "Pan the camera"),
        ("Mouse wheel", "Zoom camera in/out"),
        ("Space / Home", "Starting view / own living Construction Yard (starting view if none)"),
        ("L", "Center the last own building or Ore Miner attack alert"),
        ("Minimap left-click / drag", "Move camera; shows ground/known ore, own forces and currently visible enemies"),
        ("Ctrl+1–9", "Save selected living units to a control group"),
        ("1–9 / double press", "Recall group / center camera on group"),
        ("F11 / Alt+Enter / Settings or Sidebar Full Screen", "Toggle full screen (remembered)"),
        ("Esc", "Cancel placement, cursor tool or selection drag first; otherwise pause / resume; replay: back to results"),
        ("F10", "Trap or free mouse (trapped by default in Full Screen, free in Windowed; Alt-Tab always frees it)"),
        ("[ / ]", "Slower / faster speed (0.5×, 1×, 1.5×, 2×; live match speed remembered)"),
        ("Left-click own unit / building", "Select it"),
        ("Left-drag", "Box-select units; box stays map-anchored while panning/zooming; empty box keeps selection"),
        ("Double-click own unit", "Select living own units of that type in the visible playfield"),
        ("Shift+left-click / Shift+left-drag", "Add or remove one own unit / add box members"),
        ("F", "Select all living fighting units (not Ore Miners)"),
        ("I", "Select and center the next standing-idle Ore Miner (or click the sidebar Miners count)"),
        ("Left-click ground (units selected)", "Move selected units"),
        ("Left-click enemy", "Attack target when a selected unit can hurt it"),
        ("Shift+left-click ground or enemy", "Queue a ground unit's move or attack (up to 32 pending); select units to see their numbered line; ordinary order or S clears it"),
        ("A, then Shift+left-click", "Queue attack-move or attack for ground units only (also after the Attack-move button); jets do not queue or strike"),
        ("Left-click ground (Barracks / War Factory selected)", "Set its rally point"),
        ("Left-click (only jets selected)", "Bomb ground/enemy; near own building, return to base"),
        ("Right-click", "Deselect or cancel selection box"),
        ("A, then left-click (units selected)", "Attack-move to ground or attack enemy; jets bomb even near own base. Attack-move (A) button is identical."),
        ("S (units selected)", "Stop; jets return to base. Stop (S) button is identical."),
        ("Sidebar Repair / Sell", "Toggle tool; left-click own buildings; right-click or Esc to finish"),
        ("Sidebar Primary", "Make selected Barracks / War Factory spawn new units"),
        ("F1–F5", "Choose Buildings, Defenses, Infantry, Vehicles, Aircraft in order"),
        ("Z X C V B N M ,", "Press the corresponding visible production card by its printed key, like a left-click"),
        ("Shift + card key", "Queue five of a unit; structures use the ordinary card action"),
        ("H", "Select and center the next own production building"),
        ("Sidebar left-click", "Queue building/unit or enter placement when READY"),
        ("Sidebar right-click", "Cancel active/queued production and refund spent credits"),
        ("Playfield left-click (placement)", "Place READY building when ghost is green, within 6-tile radius"),
        ("Playfield right-click (placement)", "Exit placement mode")
    ];
    private Button _back = null!;
    private Control? _returnFocus;
    private Control? _previousPanel;
    public override void _Ready()
    {
        Name = "ControlsPage";
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;
        var dim = new ColorRect { Color = new Color("#10181d"), MouseFilter = MouseFilterEnum.Stop };
        dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(dim);
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        dim.AddChild(center);
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(820, 600) };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#1c2a30"), BorderColor = new Color("#68848b"),
            BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            ContentMarginLeft = 24, ContentMarginRight = 24, ContentMarginTop = 20, ContentMarginBottom = 20
        });
        center.AddChild(panel);
        var col = new VBoxContainer();
        panel.AddChild(col);
        var title = new Label { Text = "CONTROLS", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 28);
        col.AddChild(title);
        var scroll = new ScrollContainer
        {
            Name = "ControlsScroll", SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FocusMode = FocusModeEnum.All,
            FollowFocus = true
        };
        col.AddChild(scroll);
        scroll.GuiInput += e =>
        {
            if (e is not InputEventKey { Pressed: true } key) return;
            int delta = key.Keycode switch
            {
                Key.Up => -42, Key.Down => 42, Key.Pageup => -(int)scroll.Size.Y,
                Key.Pagedown => (int)scroll.Size.Y, Key.Home => -100000, Key.End => 100000,
                _ => 0
            };
            if (delta == 0) return;
            scroll.ScrollVertical += delta;
            scroll.AcceptEvent();
        };
        var table = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        table.AddThemeConstantOverride("h_separation", 18);
        table.AddThemeConstantOverride("v_separation", 9);
        scroll.AddChild(table);
        foreach (var (input, action) in Rows)
        {
            var left = new Label { Text = input, CustomMinimumSize = new Vector2(300, 0),
                AutowrapMode = TextServer.AutowrapMode.WordSmart };
            left.AddThemeColorOverride("font_color", new Color("#f9db8a"));
            table.AddChild(left);
            table.AddChild(new Label { Text = action, CustomMinimumSize = new Vector2(420, 0),
                AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill });
        }
        _back = new Button { Name = "ControlsBack", Text = "Back  (Esc)", CustomMinimumSize = new Vector2(0, 42) };
        _back.Pressed += Close;
        col.AddChild(_back);
    }

    public void Open(Control returnFocus, Control previousPanel)
    {
        _returnFocus = returnFocus;
        _previousPanel = previousPanel;
        previousPanel.Visible = false;
        Visible = true;
        var scroll = (ScrollContainer)FindChild("ControlsScroll", true, false)!;
        scroll.ScrollVertical = 0;
        scroll.GrabFocus();
    }

    public void Close()
    {
        Visible = false;
        if (_previousPanel is not null) _previousPanel.Visible = true;
        _returnFocus?.GrabFocus();
    }
}
