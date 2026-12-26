using Godot;
using Rts.Core.Rules;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>
/// Shared, scrollable in-game Field Guide for both StartScreen and PauseOverlay.
/// Displays live stats read from <see cref="RulesDatabase"/> at run time plus number-free C7 field notes.
/// Works with keyboard and mouse at 1280x720 and 1920x1080.
/// </summary>
public partial class FieldGuidePage : Control
{
    private enum EntryKind { Unit, Building }
    private enum FilterKind { All, Units, Buildings }
    private sealed record GuideEntry(EntryKind Kind, string Id, string DisplayName, string Tag, ProductionTab Tab);

    private RulesDatabase? _rules;
    private readonly List<GuideEntry> _allEntries = [];
    private readonly List<GuideEntry> _visibleEntries = [];
    private FilterKind _filter = FilterKind.All;

    private Button _filterAll = null!;
    private Button _filterUnits = null!;
    private Button _filterBuildings = null!;
    private ItemList _list = null!;
    private ScrollContainer _detailScroll = null!;
    private VBoxContainer _detailBox = null!;
    private Button _back = null!;

    private Control? _returnFocus;
    private Control? _previousPanel;

    public FieldGuidePage() { }

    public FieldGuidePage(RulesDatabase rules)
    {
        _rules = rules;
    }

    public void SetRules(RulesDatabase rules)
    {
        _rules = rules;
        if (IsInsideTree())
        {
            RebuildEntries();
            ApplyFilter(_filter);
        }
    }

    public override void _Ready()
    {
        Name = "FieldGuidePage";
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;

        var dim = new ColorRect { Color = new Color("#10181d"), MouseFilter = MouseFilterEnum.Stop };
        dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(dim);

        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        dim.AddChild(center);

        // 960x620 fits comfortably inside 1280x720 and centers cleanly at 1920x1080.
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(960, 620) };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#1c2a30"),
            BorderColor = new Color("#68848b"),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            ContentMarginLeft = 24,
            ContentMarginRight = 24,
            ContentMarginTop = 20,
            ContentMarginBottom = 20
        });
        center.AddChild(panel);

        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 10);
        panel.AddChild(col);

        var title = new Label { Text = "FIELD GUIDE", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 28);
        title.AddThemeColorOverride("font_color", new Color("#e4f2e9"));
        col.AddChild(title);

        var subtitle = new Label
        {
            Text = "Up / Down to choose   ·   PgUp / PgDn to scroll   ·   Esc to close",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        subtitle.AddThemeColorOverride("font_color", new Color("#9fb8be"));
        col.AddChild(subtitle);

        var body = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 18);
        col.AddChild(body);

        // Left column: filter buttons + ItemList
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(270, 0), SizeFlagsVertical = SizeFlags.ExpandFill };
        left.AddThemeConstantOverride("separation", 8);
        body.AddChild(left);

        var filterBar = new HBoxContainer();
        filterBar.AddThemeConstantOverride("separation", 6);
        left.AddChild(filterBar);

        _filterAll = MakeFilterButton("FilterAll", "All", FilterKind.All);
        _filterUnits = MakeFilterButton("FilterUnits", "Units", FilterKind.Units);
        _filterBuildings = MakeFilterButton("FilterBuildings", "Buildings", FilterKind.Buildings);
        filterBar.AddChild(_filterAll);
        filterBar.AddChild(_filterUnits);
        filterBar.AddChild(_filterBuildings);

        _list = new ItemList
        {
            Name = "FieldGuideList",
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(270, 0)
        };
        _list.ItemSelected += OnEntrySelected;
        _list.GuiInput += OnScrollShortcutInput;
        left.AddChild(_list);

        // Right column: scrollable live stat card + C7 field note
        _detailScroll = new ScrollContainer
        {
            Name = "FieldGuideScroll",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FocusMode = FocusModeEnum.All,
            FollowFocus = true
        };
        _detailScroll.GuiInput += OnScrollShortcutInput;
        body.AddChild(_detailScroll);

        _detailBox = new VBoxContainer
        {
            Name = "FieldGuideDetail",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _detailBox.AddThemeConstantOverride("separation", 10);
        _detailScroll.AddChild(_detailBox);

        _back = new Button
        {
            Name = "FieldGuideBack",
            Text = "Back  (Esc)",
            CustomMinimumSize = new Vector2(0, 42)
        };
        _back.Pressed += Close;
        col.AddChild(_back);

        RebuildEntries();
        ApplyFilter(FilterKind.All);
    }

    public void Open(Control returnFocus, Control previousPanel)
    {
        _returnFocus = returnFocus;
        _previousPanel = previousPanel;
        previousPanel.Visible = false;
        Visible = true;
        _detailScroll.ScrollVertical = 0;

        if (_list.ItemCount > 0 && _list.GetSelectedItems().Length == 0)
        {
            _list.Select(0);
            OnEntrySelected(0);
        }

        _list.GrabFocus();
    }

    public void Close()
    {
        Visible = false;
        if (_previousPanel is not null) _previousPanel.Visible = true;
        _returnFocus?.GrabFocus();
    }

    private Button MakeFilterButton(string name, string text, FilterKind kind)
    {
        var btn = new Button
        {
            Name = name,
            Text = text,
            ToggleMode = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 34)
        };
        btn.Pressed += () => ApplyFilter(kind);
        return btn;
    }

    public void ApplyTextLayout()
    {
        if (_list is null) return;
        bool large = TextSizePreferences.Current == UiTextSize.Large;
        var left = (VBoxContainer)_list.GetParent();
        left.CustomMinimumSize = new Vector2(large ? 360 : 270, 0);
        _list.CustomMinimumSize = new Vector2(large ? 360 : 270, 0);
        if (_detailBox.FindChild("WarheadGrid", true, false) is GridContainer wh)
            wh.Columns = large ? 2 : 5;
    }

    private void RebuildEntries()
    {
        _allEntries.Clear();
        if (_rules is null) return;

        foreach (string id in _rules.UnitIds)
        {
            UnitDef u = _rules.GetUnit(id);
            var tab = ProductionQueue.TabForUnitCategory(u.Category);
            string tag = tab switch { ProductionTab.Infantry => "Infantry", ProductionTab.Vehicles => "Vehicle", _ => "Aircraft" };
            _allEntries.Add(new GuideEntry(EntryKind.Unit, id, u.DisplayName, tag, tab));
        }

        foreach (string id in _rules.BuildingIds)
        {
            BuildingDef b = _rules.GetBuilding(id);
            string tag = b.Category == BuildingCategories.Defense ? "Defense" : "Building";
            _allEntries.Add(new GuideEntry(EntryKind.Building, id, b.DisplayName, tag, ProductionQueue.TabForBuilding(b)));
        }
        // Same five categories and priority as the production sidebar. The
        // Construction Yard is not buildable, but belongs first in Buildings.
        _allEntries.Sort((a, b) =>
        {
            int category = GuideTabOrder(a.Tab).CompareTo(GuideTabOrder(b.Tab));
            if (category != 0) return category;
            int priority = (a.Id == "conyard" ? -1 : SidebarUI.CardPriority(a.Id))
                .CompareTo(b.Id == "conyard" ? -1 : SidebarUI.CardPriority(b.Id));
            return priority != 0 ? priority : StringComparer.Ordinal.Compare(a.Id, b.Id);
        });
    }

    private static int GuideTabOrder(ProductionTab tab) => tab switch
    {
        ProductionTab.Buildings => 0, ProductionTab.Defenses => 1, ProductionTab.Infantry => 2,
        ProductionTab.Vehicles => 3, _ => 4
    };

    private void ApplyFilter(FilterKind kind)
    {
        _filter = kind;
        _filterAll.ButtonPressed = kind == FilterKind.All;
        _filterUnits.ButtonPressed = kind == FilterKind.Units;
        _filterBuildings.ButtonPressed = kind == FilterKind.Buildings;

        _visibleEntries.Clear();
        _list.Clear();

        foreach (GuideEntry entry in _allEntries)
        {
            if (kind == FilterKind.Units && entry.Kind != EntryKind.Unit) continue;
            if (kind == FilterKind.Buildings && entry.Kind != EntryKind.Building) continue;

            _visibleEntries.Add(entry);
            _list.AddItem($"{entry.DisplayName}  [{entry.Tag}]");
        }

        if (_visibleEntries.Count > 0)
        {
            _list.Select(0);
            OnEntrySelected(0);
        }
        else
        {
            ClearDetail();
        }
    }

    private void OnEntrySelected(long index)
    {
        if (_rules is null || index < 0 || index >= _visibleEntries.Count) return;
        GuideEntry entry = _visibleEntries[(int)index];
        RenderEntry(entry);
        _detailScroll.ScrollVertical = 0;
    }

    private void RenderEntry(GuideEntry entry)
    {
        ClearDetail();
        if (_rules is null) return;

        var header = new Label { Text = entry.DisplayName };
        header.AddThemeFontSizeOverride("font_size", 24);
        header.AddThemeColorOverride("font_color", new Color("#e4f2e9"));
        _detailBox.AddChild(header);

        var sub = new Label { Text = $"{entry.Tag}" };
        sub.AddThemeColorOverride("font_color", new Color("#9fb8be"));
        _detailBox.AddChild(sub);

        IReadOnlyList<(string Label, string Value)> stats;
        WarheadDef? warhead = null;
        string note;

        if (entry.Kind == EntryKind.Unit)
        {
            UnitDef unit = _rules.GetUnit(entry.Id);
            stats = FieldGuideData.BuildUnitStats(_rules, unit);
            warhead = unit.Warhead ?? unit.Bomb?.Warhead;
            note = FieldGuideData.GetUnitNote(entry.Id);
        }
        else
        {
            BuildingDef building = _rules.GetBuilding(entry.Id);
            stats = FieldGuideData.BuildBuildingStats(_rules, building);
            warhead = building.Warhead;
            note = FieldGuideData.GetBuildingNote(entry.Id);
        }

        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 16);
        grid.AddThemeConstantOverride("v_separation", 6);
        _detailBox.AddChild(grid);

        foreach (var (label, value) in stats)
        {
            var k = new Label
            {
                Text = label,
                CustomMinimumSize = new Vector2(160, 0),
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            k.AddThemeColorOverride("font_color", new Color("#f9db8a"));
            grid.AddChild(k);

            var v = new Label
            {
                Text = value,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            grid.AddChild(v);
        }

        if (warhead is not null)
        {
            var whTitle = new Label { Text = $"WARHEAD MATCHUPS  ({warhead.Id})" };
            whTitle.AddThemeColorOverride("font_color", new Color("#f9db8a"));
            _detailBox.AddChild(whTitle);

            var whRow = new GridContainer { Name = "WarheadGrid", Columns = TextSizePreferences.Current == UiTextSize.Large ? 2 : 5,
                SizeFlagsHorizontal = SizeFlags.ExpandFill };
            whRow.AddThemeConstantOverride("h_separation", 12);
            whRow.AddThemeConstantOverride("v_separation", 4);
            _detailBox.AddChild(whRow);

            foreach (var (armor, pct) in FieldGuideData.BuildWarheadMultipliers(_rules, warhead))
            {
                var cell = new Label
                {
                    Text = $"{armor}: {pct}%",
                    SizeFlagsHorizontal = SizeFlags.ExpandFill
                };
                if (pct >= 110) cell.AddThemeColorOverride("font_color", new Color("#9be6a8"));
                else if (pct <= 40) cell.AddThemeColorOverride("font_color", new Color("#e6a89b"));
                whRow.AddChild(cell);
            }
        }

        var notesHeader = new Label { Text = "FIELD NOTES" };
        notesHeader.AddThemeColorOverride("font_color", new Color("#f9db8a"));
        _detailBox.AddChild(notesHeader);

        var notesLabel = new Label
        {
            Text = note,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _detailBox.AddChild(notesLabel);
        TextSizePreferences.ApplyTree(_detailBox);
    }

    private void ClearDetail()
    {
        foreach (Node child in _detailBox.GetChildren())
        {
            _detailBox.RemoveChild(child);
            child.QueueFree();
        }
    }

    private void OnScrollShortcutInput(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true } key) return;
        int delta = key.Keycode switch
        {
            Key.Pageup => -(int)System.Math.Max(120, _detailScroll.Size.Y * 0.8f),
            Key.Pagedown => (int)System.Math.Max(120, _detailScroll.Size.Y * 0.8f),
            Key.Home when _detailScroll.HasFocus() => -100000,
            Key.End when _detailScroll.HasFocus() => 100000,
            Key.Up when _detailScroll.HasFocus() => -42,
            Key.Down when _detailScroll.HasFocus() => 42,
            _ => 0
        };
        if (delta == 0) return;
        _detailScroll.ScrollVertical += delta;
        GetViewport().SetInputAsHandled();
    }
}
