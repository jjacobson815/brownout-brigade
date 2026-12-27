using Godot;

namespace Rts.GodotApp;

/// <summary>Optional, nonmodal offer. No world or replay access from the view.</summary>
public partial class ConcessionOfferOverlay : CanvasLayer
{
    private SimDriver _sim = null!;

    public override void _Ready()
    {
        _sim = GetParent<SimDriver>();
        Layer = 9;
        Visible = false;
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(center);
        var panel = new PanelContainer { Name = "ConcessionPanel", CustomMinimumSize = new Vector2(500, 0),
            MouseFilter = Control.MouseFilterEnum.Stop };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#1c2a30"), BorderColor = new Color("#68848b"),
            BorderWidthLeft=1, BorderWidthTop=1, BorderWidthRight=1, BorderWidthBottom=1,
            ContentMarginLeft=20, ContentMarginRight=20, ContentMarginTop=14, ContentMarginBottom=14
        });
        center.AddChild(panel);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 10);
        panel.AddChild(column);
        var title = new Label { Text = "The opponent offers to surrender.", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 20);
        column.AddChild(title);
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        column.AddChild(buttons);
        var accept = new Button { Name = "AcceptConcession", Text = "Accept victory", CustomMinimumSize = new Vector2(170,44) };
        var decline = new Button { Name = "DeclineConcession", Text = "Not yet, let me finish", CustomMinimumSize = new Vector2(230,44) };
        buttons.AddChild(accept);
        buttons.AddChild(decline);
        accept.Pressed += () => Decide(true);
        decline.Pressed += () => Decide(false);
    }

    private void Decide(bool accept)
    {
        _sim.DecideConcession(accept);
        Visible = false;
    }

    public override void _Process(double delta) => Visible = _sim.ConcessionOffered && !GetTree().Paused;
}
