using Godot;

namespace Rts.GodotApp;

/// <summary>Optional, nonmodal offer. No world or replay access from the view.</summary>
public partial class ConcessionOfferOverlay : CanvasLayer
{
    private SimDriver _sim = null!;
    private Button _accept = null!;
    private Button _decline = null!;
    private double _guardSeconds;

    public override void _Ready()
    {
        _sim = GetParent<SimDriver>();
        Layer = 9;
        Visible = false;
        // Center above the playfield, not over a place where players give
        // orders. Leave the existing clock, speed badge, menu and sidebar clear.
        var top = new HBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            AnchorRight = 1, OffsetRight = -240,
            OffsetTop = 64, OffsetBottom = 64,
            GrowVertical = Control.GrowDirection.End,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        AddChild(top);
        var panel = new PanelContainer { Name = "ConcessionPanel", CustomMinimumSize = new Vector2(500, 0),
            MouseFilter = Control.MouseFilterEnum.Stop };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#1c2a30"), BorderColor = new Color("#68848b"),
            BorderWidthLeft=1, BorderWidthTop=1, BorderWidthRight=1, BorderWidthBottom=1,
            ContentMarginLeft=20, ContentMarginRight=20, ContentMarginTop=14, ContentMarginBottom=14
        });
        top.AddChild(panel);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 10);
        panel.AddChild(column);
        var title = new Label { Text = "The opponent offers to surrender.", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 20);
        column.AddChild(title);
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        column.AddChild(buttons);
        _accept = new Button { Name = "AcceptConcession", Text = "Accept victory", CustomMinimumSize = new Vector2(170,44),
            FocusMode = Control.FocusModeEnum.None, Disabled = true };
        _decline = new Button { Name = "DeclineConcession", Text = "Not yet, let me finish", CustomMinimumSize = new Vector2(230,44),
            FocusMode = Control.FocusModeEnum.None, Disabled = true };
        buttons.AddChild(_accept);
        buttons.AddChild(_decline);
        _accept.Pressed += () => Decide(true);
        _decline.Pressed += () => Decide(false);
    }

    private void Decide(bool accept)
    {
        if (!Visible || _guardSeconds > 0 || GetTree().Paused || !_sim.ConcessionOffered) return;
        _sim.DecideConcession(accept);
        Visible = false;
    }

    public override void _Process(double delta)
    {
        bool show = _sim.ConcessionOffered && !GetTree().Paused;
        if (!show)
        {
            Visible = false;
            _accept.Disabled = _decline.Disabled = true;
            return;
        }
        if (!Visible)
        {
            // Presentation seconds, independent of accelerated match speed.
            // Do not consume the frame that first reveals the offer.
            _guardSeconds = 1;
            _accept.Disabled = _decline.Disabled = true;
            Visible = true;
            return;
        }
        _guardSeconds = System.Math.Max(0, _guardSeconds - delta);
        _accept.Disabled = _decline.Disabled = _guardSeconds > 0;
    }
}
