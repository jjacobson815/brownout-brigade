using Godot;

namespace Rts.GodotApp;

/// <summary>Shared local preferences; when a match is paused, apply changes to its live view too.</summary>
public partial class SettingsPage : Control
{
    private readonly SimDriver? _sim;
    private readonly Action<TeamPalette>? _paletteChanged;
    private HSlider _volume = null!;
    private CheckButton _mute = null!, _hints = null!, _reduced = null!, _fullScreen = null!;
    private OptionButton _speed = null!, _palette = null!, _textSize = null!;
    private Control? _returnFocus, _previousPanel;

    public SettingsPage() { }
    public SettingsPage(SimDriver sim) => _sim = sim;
    public SettingsPage(Action<TeamPalette> paletteChanged) => _paletteChanged = paletteChanged;

    public override void _Ready()
    {
        Name = "SettingsPage";
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;
        var dim = new ColorRect { Color = new Color("#10181d"), MouseFilter = MouseFilterEnum.Stop };
        dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(dim);
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        dim.AddChild(center);
        var panel = new PanelContainer { Name = "SettingsPanel", CustomMinimumSize = new Vector2(500, 0) };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#1c2a30"), BorderColor = new Color("#68848b"),
            BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            ContentMarginLeft = 28, ContentMarginRight = 28, ContentMarginTop = 20, ContentMarginBottom = 20
        });
        center.AddChild(panel);
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 12);
        panel.AddChild(col);
        var title = new Label { Text = "SETTINGS", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 28);
        col.AddChild(title);
        col.AddChild(new Label { Text = "Sound volume" });
        _volume = new HSlider { Name = "SoundVolume", MinValue = 0, MaxValue = 100, Step = 5,
            CustomMinimumSize = new Vector2(300, 28), TooltipText = "Sound volume" };
        _volume.ValueChanged += value =>
        {
            if (_sim is not null) _sim.Audio.SetVolume((float)(value / 100));
            else SkirmishAudio.SaveSettings((float)(value / 100), _mute.ButtonPressed);
        };
        col.AddChild(_volume);
        _mute = new CheckButton { Name = "MuteSound", Text = "Mute sound" };
        _mute.Toggled += enabled =>
        {
            if (_sim is not null) _sim.Audio.SetMuted(enabled);
            else SkirmishAudio.SaveSettings(SkirmishAudio.ReadSettings().Volume, enabled);
        };
        col.AddChild(_mute);
        _hints = new CheckButton { Name = "Hints", Text = "Hints" };
        _hints.Toggled += enabled => { if (_sim is not null) _sim.SetHintsEnabled(enabled); else HintPreferences.Save(enabled); };
        col.AddChild(_hints);
        _reduced = new CheckButton { Name = "ReducedEffects", Text = "Reduced effects",
            TooltipText = "Hide extra tracks and dust, dynamic flashes and camera shake" };
        _reduced.Toggled += enabled => { if (_sim is not null) _sim.SetReducedEffects(enabled); else EffectsPreferences.Save(enabled); };
        col.AddChild(_reduced);
        var row = new HBoxContainer();
        row.AddChild(new Label { Text = "Game speed [ / ]", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _speed = new OptionButton { Name = "MatchSpeed", CustomMinimumSize = new Vector2(96, 0) };
        foreach (var speed in Enum.GetValues<MatchSpeed>()) _speed.AddItem(MatchSpeedPreferences.Label(speed));
        _speed.ItemSelected += index =>
        {
            if (_sim is not null) _sim.SetMatchSpeed((MatchSpeed)index);
            else MatchSpeedPreferences.Save((MatchSpeed)index);
        };
        row.AddChild(_speed);
        col.AddChild(row);
        var paletteRow = new HBoxContainer();
        paletteRow.AddChild(new Label { Text = "Team colors", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _palette = new OptionButton { Name = "TeamPalette", CustomMinimumSize = new Vector2(195, 0) };
        foreach (var palette in Enum.GetValues<TeamPalette>()) _palette.AddItem(TeamPalettePreferences.Label(palette));
        _palette.ItemSelected += index =>
        {
            var palette = (TeamPalette)index;
            if (_sim is not null) _sim.SetTeamPalette(palette);
            else
            {
                TeamPalettePreferences.Save(palette);
                _paletteChanged?.Invoke(palette);
            }
        };
        paletteRow.AddChild(_palette);
        col.AddChild(paletteRow);
        var textRow = new HBoxContainer();
        textRow.AddChild(new Label { Text = "Text size", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _textSize = new OptionButton { Name = "TextSize", CustomMinimumSize = new Vector2(195, 0) };
        _textSize.AddItem("Normal");
        _textSize.AddItem("Large (125%)");
        _textSize.ItemSelected += index =>
        {
            TextSizePreferences.Save((UiTextSize)index);
            TextSizePreferences.ApplyTree(_sim is not null ? _sim : GetParent());
        };
        textRow.AddChild(_textSize);
        col.AddChild(textRow);
        _fullScreen = new CheckButton { Name = "FullScreenToggle", Text = "Full screen  (F11)" };
        _fullScreen.Toggled += enabled =>
        {
            if (FindDisplaySettings() is { } display)
            {
                display.SetFullScreen(enabled);
            }
            else
            {
                using var cfg = new ConfigFile();
                cfg.Load("user://settings.cfg");
                cfg.SetValue("display", "full_screen", enabled);
                cfg.Save("user://settings.cfg");
            }
        };
        col.AddChild(_fullScreen);
        var back = new Button { Name = "SettingsBack", Text = "Back  (Esc)", CustomMinimumSize = new Vector2(0, 42) };
        back.Pressed += Close;
        col.AddChild(back);
    }

    public void Open(Control returnFocus, Control previousPanel)
    {
        _returnFocus = returnFocus;
        _previousPanel = previousPanel;
        var audio = _sim is null ? SkirmishAudio.ReadSettings() : (_sim.Audio.Volume, _sim.Audio.Muted);
        _volume.SetValueNoSignal(audio.Item1 * 100);
        _mute.SetPressedNoSignal(audio.Item2);
        _hints.SetPressedNoSignal(_sim?.HintsEnabled ?? HintPreferences.Load());
        _reduced.SetPressedNoSignal(_sim?.ReducedEffects ?? EffectsPreferences.Load());
        _speed.Select((int)(_sim?.Speed ?? MatchSpeedPreferences.Load()));
        _palette.Select((int)(_sim?.Palette ?? TeamPalettePreferences.Load()));
        _textSize.Select((int)TextSizePreferences.Current);
        _fullScreen.SetPressedNoSignal(ReadFullScreenState());
        previousPanel.Visible = false;
        Visible = true;
        _volume.GrabFocus();
    }

    public void Close()
    {
        Visible = false;
        if (_previousPanel is not null) _previousPanel.Visible = true;
        _returnFocus?.GrabFocus();
    }

    private DisplaySettings? FindDisplaySettings() =>
        _sim?.GetNodeOrNull<DisplaySettings>("DisplaySettings")
        ?? GetTree().CurrentScene?.GetNodeOrNull<DisplaySettings>("DisplaySettings");

    private bool ReadFullScreenState()
    {
        if (FindDisplaySettings() is { } display) return display.IsFullScreen;
        using var cfg = new ConfigFile();
        return cfg.Load("user://settings.cfg") == Error.Ok && cfg.GetValue("display", "full_screen", false).AsBool();
    }
}
