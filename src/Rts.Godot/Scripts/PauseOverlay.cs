using Godot;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>Local skirmish menu. Pausing the tree stops both the simulation and the opponent.</summary>
public partial class PauseOverlay : CanvasLayer
{
    private SimDriver _sim = null!;
    private Button _resume = null!;
    private SettingsPage _settings = null!;
    private bool _leaving;
    private MatchSaveDialog _saveDialog = null!;
    private PanelContainer _panel = null!;
    private Button _save = null!;
    private ControlsPage _controls = null!;
    private FieldGuidePage _fieldGuide = null!;

    public override void _Ready()
    {
        _sim = GetParent<SimDriver>();
        ProcessMode = ProcessModeEnum.Always;
        Layer = 20;
        Visible = false;
        var dim = new ColorRect { Color = new Color(0f, 0f, 0f, .72f), MouseFilter = Control.MouseFilterEnum.Stop };
        dim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(dim);
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        dim.AddChild(center);
        var panel = _panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#1c2a30"), BorderColor = new Color("#68848b"),
            BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            ContentMarginLeft = 28, ContentMarginRight = 28, ContentMarginTop = 24, ContentMarginBottom = 24
        });
        center.AddChild(panel);
        var column = new VBoxContainer();
        panel.AddChild(column);
        column.AddThemeConstantOverride("separation", 12);
        bool isMission = _sim.MatchChoice.MissionId is not null;
        var title = new Label { Text = isMission ? "MISSION PAUSED" : "SKIRMISH PAUSED", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 28);
        column.AddChild(title);
        _resume = AddButton(column, "Resume", "Resume", Resume);
        AddButton(column, "Restart", isMission ? "Restart mission" : "Restart match", () => Leave(SkirmishLaunch.MatchScene));
        AddButton(column, "ChangeMap", isMission ? "Mission select" : "Change map / difficulty", () => Leave(SkirmishLaunch.MenuScene));
        _save = AddButton(column, "SaveAndQuit", "Save and quit", ConfirmSave);
        AddButton(column, "Quit", "Quit to desktop", () =>
        {
            if (_leaving) return;
            _leaving = true;
            GetTree().Quit();
        });
        var settings = new Button { Name = "Settings", Text = "Settings", CustomMinimumSize = new Vector2(300, 48) };
        column.AddChild(settings);
        settings.Pressed += () => _settings.Open(settings, panel);
        var refsRow = new HBoxContainer { CustomMinimumSize = new Vector2(300, 44) };
        refsRow.AddThemeConstantOverride("separation", 8);
        var controls = new Button { Name = "Controls", Text = "Controls", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        controls.Pressed += () => _controls.Open(controls, panel);
        var fieldGuide = new Button { Name = "FieldGuide", Text = "Field guide", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        fieldGuide.Pressed += () => _fieldGuide.Open(fieldGuide, panel);
        refsRow.AddChild(controls);
        refsRow.AddChild(fieldGuide);
        column.AddChild(refsRow);
        column.AddChild(new Label { Text = "Esc to resume", HorizontalAlignment = HorizontalAlignment.Center });
        _settings = new SettingsPage(_sim);
        AddChild(_settings);
        _controls = new ControlsPage();
        AddChild(_controls);
        _fieldGuide = new FieldGuidePage(_sim.Rules);
        AddChild(_fieldGuide);
        _saveDialog = new MatchSaveDialog();
        AddChild(_saveDialog);
    }

    private static Button AddButton(VBoxContainer parent, string name, string text, Action action)
    {
        var button = new Button { Name = name, Text = text, CustomMinimumSize = new Vector2(300, 48) };
        parent.AddChild(button);
        button.Pressed += action;
        return button;
    }

    public void Open()
    {
        var snapshot = _sim.CurrentSnapshot;
        if (Visible || _leaving || snapshot.Match.Phase == MatchPhase.Ended ||
            snapshot.GetPlayer(SimDriver.LocalPlayerId)?.IsDefeated == true) return;
        Visible = true;
        _sim.Audio.SetPaused(true);
        GetTree().Paused = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        MouseCursors.Show(PlayfieldCursor.Arrow);
        _resume.GrabFocus();
    }

    public override void _Input(InputEvent @event)
    {
        if (Visible && @event is InputEventKey { Keycode: Key.Escape, Pressed: true, Echo: false })
        {
            GetViewport().SetInputAsHandled();
            if (_saveDialog.Visible) _saveDialog.Cancel();
            else if (_settings.Visible) _settings.Close();
            else if (_fieldGuide.Visible) _fieldGuide.Close();
            else if (_controls.Visible) _controls.Close();
            else Resume();
        }
    }

    private void ConfirmSave()
    {
        if (_leaving || !Visible) return;
        if (!File.Exists(MatchSaveSlot.Path))
        {
            WriteSave();
            return;
        }
        _panel.Hide();
        _saveDialog.Open("Saving will replace your previous saved match. Continue?",
            "Replace saved match", WriteSave, "Cancel", CloseSaveDialog);
    }

    private void CloseSaveDialog()
    {
        _saveDialog.Close();
        _panel.Show();
        _save.GrabFocus();
    }

    private void WriteSave()
    {
        if (_leaving || !Visible) return;
        try
        {
            _sim.SaveMatch(MatchSaveSlot.Path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Rts.Core.Replay.ReplayValidationException)
        {
            _panel.Hide();
            _saveDialog.Open("Could not save your match. Check free disk space and folder permissions, then try again. Your match is still open.",
                "Try again", ConfirmSave, "Keep playing", () => { CloseSaveDialog(); Resume(); });
            return;
        }
        // Save and quit returns to the menu, retaining the slot for Continue.
        Leave(SkirmishLaunch.MenuScene);
    }

    private void Resume()
    {
        if (_leaving || !Visible) return;
        _resume.ReleaseFocus();
        if (GetViewport().GuiGetFocusOwner() is { } focused) focused.ReleaseFocus();
        Visible = false;
        GetTree().Paused = false;
        _sim.Audio.SetPaused(false);
    }

    private void Leave(string scene)
    {
        if (_leaving) return;
        _leaving = true;
        SkirmishLaunch.Select(_sim.MatchChoice);
        GetTree().Paused = false;
        SkirmishLaunch.ChangeScene(GetTree(), scene);
    }
}
