using Godot;

namespace Rts.GodotApp;

/// <summary>Modal, keyboard-accessible save/continue feedback shared by both menus.</summary>
internal partial class MatchSaveDialog : Control
{
    private Label _message = null!;
    private ProgressBar _progress = null!;
    private Button _primary = null!;
    private Button _secondary = null!;
    private Action? _accept;
    private Action? _cancel;

    public override void _Ready()
    {
        Name = "MatchSaveDialog";
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        var dim = new ColorRect { Color = new Color("#000000b8"), MouseFilter = MouseFilterEnum.Stop };
        dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(dim);
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        dim.AddChild(center);
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#1c2a30"), BorderColor = new Color("#68848b"),
            BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            ContentMarginLeft = 28, ContentMarginRight = 28, ContentMarginTop = 24, ContentMarginBottom = 24
        });
        center.AddChild(panel);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 14);
        panel.AddChild(column);
        _message = new Label { Name = "SaveMessage", CustomMinimumSize = new Vector2(460, 0),
            AutowrapMode = TextServer.AutowrapMode.WordSmart, HorizontalAlignment = HorizontalAlignment.Center };
        column.AddChild(_message);
        _progress = new ProgressBar { Name = "RestoreProgress", MaxValue = 100, CustomMinimumSize = new Vector2(0, 26) };
        column.AddChild(_progress);
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", 12);
        column.AddChild(row);
        _primary = new Button { Name = "SavePrimary", CustomMinimumSize = new Vector2(180, 44) };
        _secondary = new Button { Name = "SaveSecondary", CustomMinimumSize = new Vector2(180, 44) };
        row.AddChild(_primary);
        row.AddChild(_secondary);
        _primary.Pressed += () => _accept?.Invoke();
        _secondary.Pressed += () => _cancel?.Invoke();
        Hide();
    }

    public void Open(string message, string? primary, Action? accept, string secondary, Action cancel, bool loading = false)
    {
        _message.Text = message;
        _accept = accept;
        _cancel = cancel;
        _primary.Text = primary ?? "";
        _primary.Visible = primary is not null;
        _secondary.Text = secondary;
        _secondary.Disabled = false;
        _progress.Visible = loading;
        _progress.Value = 0;
        Show();
        TextSizePreferences.ApplyTree(this);
        _secondary.GrabFocus(); // Safe default: never replace a slot or start another match on Enter.
    }

    public void UpdateProgress(int percent) => _progress.Value = percent;

    public void Canceling()
    {
        _message.Text = "Canceling load…";
        _secondary.Disabled = true;
    }

    public void Cancel()
    {
        if (Visible && !_secondary.Disabled) _cancel?.Invoke();
    }

    public void Close()
    {
        Hide();
        _accept = null;
        _cancel = null;
    }
}
