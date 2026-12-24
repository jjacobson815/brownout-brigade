using Godot;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>Match result and navigation. Every new match constructs a completely new scene and world.</summary>
public partial class MatchOverlay : CanvasLayer
{
    private SimDriver _sim = null!;
    private Label _title = null!;
    private Button _again = null!;
    private bool _leaving;

    public override void _Ready()
    {
        _sim = GetParent<SimDriver>();
        Layer = 10;
        Visible = false;
        var dim = new ColorRect { Color = new Color(0f, 0f, 0f, 0.55f), MouseFilter = Control.MouseFilterEnum.Stop };
        dim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(dim);
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        dim.AddChild(center);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 20);
        center.AddChild(column);
        _title = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _title.AddThemeFontSizeOverride("font_size", 64);
        column.AddChild(_title);
        _again = new Button { Name = "PlayAgain", Text = "Play again", CustomMinimumSize = new Vector2(300, 50) };
        var change = new Button { Name = "ChangeMap", Text = "Change map / difficulty", CustomMinimumSize = new Vector2(300, 50) };
        column.AddChild(_again);
        column.AddChild(change);
        _again.Pressed += () => Leave(SkirmishLaunch.MatchScene);
        change.Pressed += () => Leave(SkirmishLaunch.MenuScene);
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
        var snap = _sim.CurrentSnapshot;
        bool ended = snap.Match.Phase == MatchPhase.Ended;
        bool localDefeated = snap.GetPlayer(SimDriver.LocalPlayerId)?.IsDefeated ?? false;
        bool show = ended || localDefeated;
        bool becomingVisible = show && !Visible;
        Visible = show;
        if (!Visible) return;

        (_title.Text, _title.Modulate) = (ended, snap.Match.WinnerPlayerId) switch
        {
            (true, SimDriver.LocalPlayerId) => ("VICTORY", new Color(0.35f, 1f, 0.45f)),
            (true, null) when snap.Players.Count(p => p.IsDefeated) > 1 => ("DRAW", new Color(0.95f, 0.85f, 0.35f)),
            _ => ("DEFEAT", new Color(1f, 0.3f, 0.3f))
        };
        if (becomingVisible)
        {
            _sim.GetNode<OrthoCamera>("Camera3D").SetProcess(false);
            _sim.GetNode<OrthoCamera>("Camera3D").SetProcessUnhandledInput(false);
            _sim.GetNode<BoxSelector>("BoxSelector").SetProcess(false);
            _sim.GetNode<BoxSelector>("BoxSelector").SetProcessUnhandledInput(false);
            Input.MouseMode = Input.MouseModeEnum.Visible;
            MouseCursors.Show(PlayfieldCursor.Arrow);
            _again.GrabFocus();
        }
    }
}
