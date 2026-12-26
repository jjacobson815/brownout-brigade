using Godot;

namespace Rts.GodotApp;

/// <summary>Read-only playback controls. The normal production sidebar is hidden.</summary>
public partial class ReplayOverlay : CanvasLayer
{
    private SimDriver _sim = null!;
    private Minimap _minimap = null!;
    private Label _clock = null!;
    private Label _status = null!;
    private Button _pause = null!;
    private readonly Dictionary<MatchSpeed, Button> _speeds = new();

    public override void _Ready()
    {
        _sim = GetParent<SimDriver>();
        Layer = 9;
        var panel = new PanelContainer
        {
            Name = "ReplayPanel", AnchorLeft = 1, AnchorRight = 1, AnchorBottom = 1,
            OffsetLeft = -240, GrowHorizontal = Control.GrowDirection.Begin, MouseFilter = Control.MouseFilterEnum.Stop
        };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#202830f5"), BorderColor = new Color("#68848b"), BorderWidthLeft = 2,
            ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 14, ContentMarginBottom = 14
        });
        AddChild(panel);
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 10);
        panel.AddChild(col);
        var title = new Label { Text = "WATCHING REPLAY", HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart };
        title.AddThemeFontSizeOverride("font_size", 18);
        col.AddChild(title);
        col.AddChild(new Label { Text = "Read-only · Whole map", HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        _clock = new Label { Name = "ReplayClock", HorizontalAlignment = HorizontalAlignment.Center };
        _clock.AddThemeFontSizeOverride("font_size", 18);
        col.AddChild(_clock);
        _minimap = new Minimap { Name = "ReplayMinimap" };
        _minimap.Initialize(_sim.GetNode<OrthoCamera>("Camera3D"));
        _minimap.SetPalette(_sim.Palette);
        col.AddChild(_minimap);
        _pause = new Button { Name = "ReplayPause", Text = "Pause", CustomMinimumSize = new Vector2(0, 44) };
        _pause.Pressed += () => _sim.SetReplayPaused(!_sim.ReplayPaused);
        col.AddChild(_pause);
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 6);
        grid.AddThemeConstantOverride("v_separation", 6);
        col.AddChild(grid);
        foreach (var speed in Enum.GetValues<MatchSpeed>())
        {
            var button = new Button
            {
                Name = "ReplaySpeed" + speed,
                Text = MatchSpeedPreferences.Label(speed),
                ToggleMode = true,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 40)
            };
            button.Pressed += () => _sim.SetMatchSpeed(speed, remember: false);
            _speeds.Add(speed, button);
            grid.AddChild(button);
        }
        _status = new Label { Name = "ReplayStatus", AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Center, CustomMinimumSize = new Vector2(0, 54) };
        col.AddChild(_status);
        col.AddChild(new Control { SizeFlagsVertical = Control.SizeFlags.ExpandFill });
        var back = new Button { Name = "ReplayBack", Text = "Back to results", CustomMinimumSize = new Vector2(0, 44) };
        back.Pressed += _sim.ReturnFromReplay;
        col.AddChild(back);
        Refresh();
    }

    public override void _Process(double delta) => Refresh();

    private void Refresh()
    {
        var snap = _sim.CurrentSnapshot;
        _minimap.SetSnapshot(snap);
        int hz = _sim.Rules.Sim.TickRateHz;
        _clock.Text = $"{Time(snap.CurrentTick, hz)} / {Time(_sim.ReplayTotalTicks, hz)}";
        _pause.Text = _sim.ReplayPaused ? "Resume" : "Pause";
        bool stopped = _sim.ReplayFinished || _sim.ReplayFailed;
        _pause.Disabled = stopped;
        foreach (var (speed, button) in _speeds)
        {
            button.SetPressedNoSignal(_sim.Speed == speed);
            button.Disabled = stopped;
        }
        _status.Text = _sim.ReplayFailed ? "Replay could not be verified. Your result is still available." :
            _sim.ReplayFinished ? "Replay finished" : _sim.ReplayPaused ? "Paused" : "Watching";
    }

    private static string Time(int tick, int hz)
    {
        int seconds = tick / System.Math.Max(1, hz);
        return $"{seconds / 60:D2}:{seconds % 60:D2}";
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey { Keycode: Key.Escape, Pressed: true, Echo: false })
        {
            GetViewport().SetInputAsHandled();
            _sim.ReturnFromReplay();
        }
    }
}
