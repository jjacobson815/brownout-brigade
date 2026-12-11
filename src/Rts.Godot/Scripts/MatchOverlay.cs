using Godot;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>
/// Full-screen Victory / Defeat / Draw banner driven by the match result in SimSnapshot.
/// </summary>
public partial class MatchOverlay : CanvasLayer
{
    private SimDriver _sim = null!;
    private Label _title = null!;

    public override void _Ready()
    {
        _sim = GetParent<SimDriver>();
        Visible = false;

        // Ignores the mouse so the player can still look around the map afterwards.
        var dim = new ColorRect
        {
            Color = new Color(0f, 0f, 0f, 0.45f),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        dim.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(dim);

        _title = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _title.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _title.AddThemeFontSizeOverride("font_size", 84);
        AddChild(_title);
    }

    public override void _Process(double delta)
    {
        var snap = _sim.CurrentSnapshot;
        bool ended = snap.Match.Phase == MatchPhase.Ended;
        bool localDefeated = snap.GetPlayer(SimDriver.LocalPlayerId)?.IsDefeated ?? false;

        Visible = ended || localDefeated;
        if (!Visible) return;

        (_title.Text, _title.Modulate) = (ended, snap.Match.WinnerPlayerId) switch
        {
            (true, SimDriver.LocalPlayerId) => ("VICTORY", new Color(0.35f, 1f, 0.45f)),
            (true, null) when snap.Players.Count(p => p.IsDefeated) > 1 => ("DRAW", new Color(0.95f, 0.85f, 0.35f)),
            _ => ("DEFEAT", new Color(1f, 0.3f, 0.3f))
        };
    }
}
