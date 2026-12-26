using Godot;
using Rts.Core.Missions;

namespace Rts.GodotApp;

/// <summary>
/// Pre-mission briefing screen displaying the mission's 3-sentence story, goals, and tactical hint.
/// Keyboard usable (Enter to launch, Esc to return) and styled consistently with StartScreen and ControlsPage.
/// </summary>
public partial class MissionBriefingOverlay : Control
{
    private Label _titleLabel = null!;
    private Label _storyLabel = null!;
    private VBoxContainer _goalsList = null!;
    private Label _hintLabel = null!;
    private Button _launchButton = null!;
    private Button _backButton = null!;
    private Control? _returnFocus;
    private Control? _previousPanel;
    private Action? _onLaunch;

    public override void _Ready()
    {
        Name = "MissionBriefingOverlay";
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;

        var dim = new ColorRect { Color = new Color("#10181d"), MouseFilter = MouseFilterEnum.Stop };
        dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(dim);

        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        dim.AddChild(center);

        var panel = new PanelContainer { CustomMinimumSize = new Vector2(760, 500) };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#1c2a30"),
            BorderColor = new Color("#68848b"),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            ContentMarginLeft = 32,
            ContentMarginRight = 32,
            ContentMarginTop = 24,
            ContentMarginBottom = 24
        });
        TextSizePreferences.AddScrollablePanel(center, panel, new Vector2(800, 650));

        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 14);
        panel.AddChild(col);

        var kicker = new Label
        {
            Text = "MISSION BRIEFING",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        kicker.AddThemeFontSizeOverride("font_size", 14);
        kicker.AddThemeColorOverride("font_color", new Color("#9ec4ce"));
        col.AddChild(kicker);

        _titleLabel = new Label
        {
            Name = "BriefingTitle",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _titleLabel.AddThemeFontSizeOverride("font_size", 30);
        _titleLabel.AddThemeColorOverride("font_color", new Color("#e4f2e9"));
        col.AddChild(_titleLabel);

        _storyLabel = new Label
        {
            Name = "BriefingStory",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(680, 0)
        };
        _storyLabel.AddThemeFontSizeOverride("font_size", 16);
        _storyLabel.AddThemeColorOverride("font_color", new Color("#dce8ec"));
        col.AddChild(_storyLabel);

        var goalsHeader = new Label { Text = "GOALS" };
        goalsHeader.AddThemeFontSizeOverride("font_size", 15);
        goalsHeader.AddThemeColorOverride("font_color", new Color("#9ec4ce"));
        col.AddChild(goalsHeader);

        _goalsList = new VBoxContainer { Name = "BriefingGoals" };
        _goalsList.AddThemeConstantOverride("separation", 6);
        col.AddChild(_goalsList);

        _hintLabel = new Label
        {
            Name = "BriefingHint",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(680, 0)
        };
        _hintLabel.AddThemeFontSizeOverride("font_size", 15);
        _hintLabel.AddThemeColorOverride("font_color", new Color("#f9db8a"));
        col.AddChild(_hintLabel);

        var spacer = new Control { SizeFlagsVertical = SizeFlags.ExpandFill };
        col.AddChild(spacer);

        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 14);
        col.AddChild(buttons);

        _launchButton = new Button
        {
            Name = "LaunchMission",
            Text = "LAUNCH MISSION",
            CustomMinimumSize = new Vector2(210, 46)
        };
        _backButton = new Button
        {
            Name = "BriefingBack",
            Text = "Back  (Esc)",
            CustomMinimumSize = new Vector2(150, 46)
        };
        buttons.AddChild(_launchButton);
        buttons.AddChild(_backButton);

        _launchButton.Pressed += () => _onLaunch?.Invoke();
        _backButton.Pressed += Close;
    }

    public void Open(MissionDefinition mission, Control returnFocus, Control previousPanel, Action onLaunch)
    {
        _returnFocus = returnFocus;
        _previousPanel = previousPanel;
        _onLaunch = onLaunch;

        _titleLabel.Text = mission.Name;
        _storyLabel.Text = mission.Briefing;

        foreach (Node child in _goalsList.GetChildren())
        {
            _goalsList.RemoveChild(child);
            child.QueueFree();
        }

        for (int i = 0; i < mission.Goals.Count; i++)
        {
            var goal = mission.Goals[i];
            string prefix = goal.Role == MissionGoalRole.Win ? "• Goal: " : "• Required: ";
            var label = new Label
            {
                Text = prefix + goal.Description,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                CustomMinimumSize = new Vector2(680, 0)
            };
            label.AddThemeFontSizeOverride("font_size", 15);
            label.AddThemeColorOverride("font_color", goal.Role == MissionGoalRole.Win
                ? new Color("#e4f2e9")
                : new Color("#f3b2a6"));
            _goalsList.AddChild(label);
            TextSizePreferences.ApplyTree(label);
        }

        if (!string.IsNullOrWhiteSpace(mission.Hint))
        {
            _hintLabel.Text = "Hint: " + mission.Hint;
            _hintLabel.Visible = true;
        }
        else
        {
            _hintLabel.Text = string.Empty;
            _hintLabel.Visible = false;
        }

        previousPanel.Visible = false;
        Visible = true;
        _launchButton.GrabFocus();
    }

    public void Close()
    {
        Visible = false;
        if (_previousPanel is not null) _previousPanel.Visible = true;
        _returnFocus?.GrabFocus();
    }
}
