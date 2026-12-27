using Godot;
using Rts.Core.Missions;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>
/// In-game mission goal list overlay displayed during mission play.
/// Reads only the viewer-safe <see cref="MissionSnapshot"/> from <see cref="SimSnapshot"/>
/// and never reveals hidden enemy locations, counts, or health.
/// </summary>
public partial class MissionGoalOverlay : CanvasLayer
{
    private SimDriver _sim = null!;
    private PanelContainer _panel = null!;
    private Label _titleLabel = null!;
    private VBoxContainer _goalsBox = null!;
    private Label _lesson = null!;
    private Button _skipHints = null!;
    private string _lastRenderKey = string.Empty;

    public override void _Ready()
    {
        _sim = GetParent<SimDriver>();
        Layer = 5;
        Visible = false;

        _panel = new PanelContainer
        {
            Name = "MissionGoalPanel",
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Position = new Vector2(14, 14),
            CustomMinimumSize = new Vector2(310, 0)
        };
        _panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.08f, 0.13f, 0.16f, 0.84f),
            BorderColor = new Color("#56747d"),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            ContentMarginLeft = 14,
            ContentMarginRight = 14,
            ContentMarginTop = 10,
            ContentMarginBottom = 10
        });
        AddChild(_panel);

        var col = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        col.AddThemeConstantOverride("separation", 6);
        _panel.AddChild(col);

        _titleLabel = new Label
        {
            Name = "MissionTitle",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _titleLabel.AddThemeFontSizeOverride("font_size", 16);
        _titleLabel.AddThemeColorOverride("font_color", new Color("#e4f2e9"));
        col.AddChild(_titleLabel);

        _goalsBox = new VBoxContainer
        {
            Name = "MissionGoalList",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _goalsBox.AddThemeConstantOverride("separation", 4);
        col.AddChild(_goalsBox);

        // Visible only in First Shift: keep the next step next to its actual
        // goal progress and the skip control clear of the production grid.
        _lesson = new Label
        {
            Name = "FirstShiftHint", Visible = false,
            CustomMinimumSize = new Vector2(282, 0),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _lesson.AddThemeFontSizeOverride("font_size", 14);
        _lesson.AddThemeColorOverride("font_color", new Color("#f9db8a"));
        col.AddChild(_lesson);
        _skipHints = new Button { Name = "SkipHints", Text = "Skip hints", Visible = false,
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin, CustomMinimumSize = new Vector2(110, 32) };
        _skipHints.Pressed += () => _sim.SetHintsEnabled(false);
        col.AddChild(_skipHints);
    }

    public override void _Process(double delta)
    {
        var snap = _sim.CurrentSnapshot;
        var mission = snap.Mission;
        if (mission is null || snap.Match.Phase == MatchPhase.Ended)
        {
            Visible = false;
            return;
        }

        Visible = true;
        string? lesson = mission.MissionId == "first_shift" ? _sim.CurrentHint : null;
        bool showLesson = lesson is not null;
        if (_lesson.Visible != showLesson || _lesson.Text != (lesson ?? string.Empty))
        {
            _lesson.Visible = _skipHints.Visible = showLesson;
            _lesson.Text = lesson ?? string.Empty;
            _panel.CallDeferred(Control.MethodName.ResetSize);
        }
        int tickRate = System.Math.Max(1, _sim.Rules.Sim.TickRateHz);
        string key = BuildRenderKey(mission, tickRate);
        if (key == _lastRenderKey)
        {
            return;
        }
        _lastRenderKey = key;

        _titleLabel.Text = mission.Name;
        foreach (Node child in _goalsBox.GetChildren())
        {
            _goalsBox.RemoveChild(child);
            child.QueueFree();
        }

        for (int i = 0; i < mission.Goals.Count; i++)
        {
            var goal = mission.Goals[i];
            var label = new Label
            {
                MouseFilter = Control.MouseFilterEnum.Ignore,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                CustomMinimumSize = new Vector2(282, 0),
                Text = FormatGoalLine(goal, tickRate)
            };
            label.AddThemeFontSizeOverride("font_size", 14);
            label.AddThemeColorOverride("font_color", goal.Status switch
            {
                MissionGoalStatus.Completed => new Color(0.45f, 0.95f, 0.55f),
                MissionGoalStatus.Failed => new Color(1f, 0.42f, 0.42f),
                _ => new Color(0.88f, 0.93f, 0.95f)
            });
            _goalsBox.AddChild(label);
            TextSizePreferences.ApplyTree(label);
        }
    }

    private static string BuildRenderKey(MissionSnapshot mission, int tickRate)
    {
        var parts = new string[mission.Goals.Count + 1];
        parts[0] = mission.MissionId;
        for (int i = 0; i < mission.Goals.Count; i++)
        {
            var g = mission.Goals[i];
            int displayCurrent = g.TargetValue is >= 200 && g.CurrentValue is { } cv
                ? cv / tickRate
                : (g.CurrentValue ?? -1);
            parts[i + 1] = $"{g.Id}:{(int)g.Status}:{displayCurrent}:{g.TargetValue ?? -1}";
        }
        return string.Join("|", parts);
    }

    private static string FormatGoalLine(MissionGoalSnapshot goal, int tickRate)
    {
        string mark = goal.Status switch
        {
            MissionGoalStatus.Completed => "[Done]",
            MissionGoalStatus.Failed => "[Failed]",
            _ => "[ ]"
        };

        string suffix = "";
        if (goal.CurrentValue is { } cur)
        {
            if (goal.TargetValue is { } target)
            {
                suffix = target >= 200
                    ? $" ({FormatSeconds(cur / tickRate)} / {FormatSeconds(target / tickRate)})"
                    : $" ({cur}/{target})";
            }
            else
            {
                suffix = $" ({cur} left)";
            }
        }

        return $"{mark} {goal.Description}{suffix}";
    }

    private static string FormatSeconds(int totalSeconds)
    {
        int mins = totalSeconds / 60;
        int secs = totalSeconds % 60;
        return $"{mins}:{secs:00}";
    }
}
