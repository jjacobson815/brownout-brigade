using Godot;
using Rts.Core.Simulation;
using Rts.Core.Units;

namespace Rts.GodotApp;

/// <summary>
/// Fixed right-hand sidebar (~240px wide): Credits, vertical Power bar,
/// Buildings/Defenses/Infantry/Vehicles/Aircraft tabs, build progress/READY tiles, right-click cancel,
/// and Repair / Sell / Primary building tools.
/// </summary>
public partial class SidebarUI : PanelContainer
{
    private sealed class TileSlot
    {
        public required Button Button { get; init; }
        public required ProgressBar Progress { get; init; }
        public required Label StatusLabel { get; init; }
        public required Panel HintHighlight { get; init; }
        public required Panel HotkeyBadge { get; init; }
        public required Label HotkeyLabel { get; init; }
        public required Control LargeContent { get; init; }
        public required Control NormalContent { get; init; }
        public required string DefId { get; init; }
    }

    private static readonly ProductionTab[] TabOrder =
        [ProductionTab.Buildings, ProductionTab.Defenses, ProductionTab.Infantry, ProductionTab.Vehicles, ProductionTab.Aircraft];
    private static readonly Key[] TabKeys = [Key.F1, Key.F2, Key.F3, Key.F4, Key.F5];
    private static readonly Key[] CardKeys = [Key.Z, Key.X, Key.C, Key.V, Key.B, Key.N, Key.M, Key.Comma];
    private static readonly string[] CardKeyText = ["Z", "X", "C", "V", "B", "N", "M", ","];

    private SimDriver _sim = null!;
    private ProductionTab _activeTab = ProductionTab.Buildings;

    private Minimap _minimap = null!;
    private Label _mapLabel = null!;
    private Label _creditsLabel = null!;
    private Label _powerLabel = null!;
    private Label _powerWarning = null!;
    private int _lastPowerShortfall;
    private ColorRect _powerFill = null!;
    private readonly Dictionary<ProductionTab, Button> _tabButtons = new();
    private Button _idleMinerBtn = null!;
    private Control _idleMinerFocus = null!;
    private SimSnapshot? _idleTabView;
    private Button _repairBtn = null!;
    private Button _sellBtn = null!;
    private Button _primaryBtn = null!;
    private Button _fullScreenBtn = null!;
    private DisplaySettings _display = null!;
    private GridContainer _grid = null!, _tabGrid = null!, _toolGrid = null!;
    private VBoxContainer _mainCol = null!;
    private ScrollContainer _mainScroll = null!, _cardScroll = null!;
    private Control _powerWarningSlot = null!, _mapLabelSlot = null!;
    private Label _hintLabel = null!;
    private Label _tutorialLabel = null!;

    private readonly Dictionary<string, TileSlot> _slotById = new();
    private string _lastCatalogKey = string.Empty;
    private PlayerSnapshot? _catalogPlayer;
    private ProductionTab _catalogTab;
    private TechItemSnapshot[] _orderedCatalog = [];
    private sealed record ExplanationTarget(Control Focus, Button Button, Func<string> Text);
    private ExplanationTarget? _hoveredExplanation;
    private ExplanationTarget? _focusedExplanation;
    private PanelContainer _explanation = null!;
    private Label _explanationText = null!;

    private void BuildExplanationPanel()
    {
        _explanation = new PanelContainer { Name = "SidebarExplanation", TopLevel = true,
            ZIndex = 20, MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        _explanation.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#17232cee"), BorderColor = new Color("#829fa2"),
            BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            ContentMarginLeft = 10, ContentMarginRight = 10, ContentMarginTop = 8, ContentMarginBottom = 8
        });
        _explanationText = new Label { Name = "SidebarExplanationText", AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(282, 0), MouseFilter = MouseFilterEnum.Ignore };
        _explanationText.AddThemeFontSizeOverride("font_size", 15);
        _explanation.AddChild(_explanationText);
        AddChild(_explanation);
    }

    // A plain focus target has no Button default Space action; arrows and Space remain camera controls.
    // Enter deliberately invokes the same action as a mouse click without a second simulation command.
    private Control Explain(Button button, Func<string> text, Action activate)
    {
        var focus = new PanelContainer { Name = "Focus_" + button.Text.Split('\n')[0].Replace(" ", "_"),
            FocusMode = FocusModeEnum.All, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass };
        focus.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        focus.AddChild(button);
        var target = new ExplanationTarget(focus, button, text);
        var border = new Panel { Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        border.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        border.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = Colors.Transparent, BorderColor = new Color("#a9e2ff"),
            BorderWidthLeft = 2, BorderWidthRight = 2, BorderWidthTop = 2, BorderWidthBottom = 2
        });
        button.AddChild(border);
        button.MouseEntered += () => _hoveredExplanation = target;
        button.GuiInput += e => { if (e is InputEventMouseMotion) _hoveredExplanation = target; };
        button.MouseExited += () => { if (_hoveredExplanation == target) _hoveredExplanation = null; };
        focus.FocusEntered += () => { _hoveredExplanation = null; _focusedExplanation = target; border.Visible = true; };
        focus.FocusExited += () => { if (_focusedExplanation == target) _focusedExplanation = null; border.Visible = false; };
        focus.GuiInput += e =>
        {
            if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Enter or Key.KpEnter })
            {
                focus.AcceptEvent();
                activate();
            }
            else if (e is InputEventKey { Keycode: Key.Up or Key.Down or Key.Left or Key.Right })
            {
                // Camera pan polls the physical arrow state each frame. Keep it from moving keyboard focus.
                focus.AcceptEvent();
            }
        };
        return focus;
    }

    private void RefreshExplanation()
    {
        var target = _hoveredExplanation ?? _focusedExplanation;
        if (target is null || !IsInstanceValid(target.Button) || !target.Button.IsVisibleInTree() ||
            target.Button.IsQueuedForDeletion())
        {
            _explanation.Visible = false;
            return;
        }
        string text = target.Text();
        if (_explanationText.Text != text)
        {
            _explanationText.Text = text;
            _explanation.ResetSize();
        }
        _explanation.Visible = true;
        var viewport = GetViewport().GetVisibleRect();
        var min = _explanation.GetCombinedMinimumSize();
        _explanation.Size = min;
        var anchor = target.Button.GetGlobalRect();
        _explanation.GlobalPosition = new Vector2(
            Mathf.Max(viewport.Position.X + 4, GlobalPosition.X - min.X - 8),
            Mathf.Clamp(anchor.GetCenter().Y - min.Y / 2, viewport.Position.Y + 4, Mathf.Max(viewport.Position.Y + 4, viewport.End.Y - min.Y - 4)));
    }

    private string ExplainCard(string defId, string description)
    {
        var view = _sim.CurrentSnapshot;
        var player = view.GetPlayer(SimDriver.LocalPlayerId);
        var item = player?.AvailableBuildings.Concat(player.AvailableUnits).FirstOrDefault(i => i.DefId == defId);
        return item is null || player is null ? description + "\nUnavailable"
            : description + "\n" + SidebarCardInfo.State(_sim.Rules, view, player, item);
    }

    public override void _Ready()
    {
        _sim = GetTree().Root.GetNode<SimDriver>("Main");
        _display = _sim.GetNode<DisplaySettings>("DisplaySettings");
        BuildLayout();
        BuildExplanationPanel();
    }

    private void BuildLayout()
    {
        var rootHBox = new HBoxContainer();
        rootHBox.SetAnchorsPreset(LayoutPreset.FullRect);
        rootHBox.AddThemeConstantOverride("separation", 8);
        AddChild(rootHBox);

        // Left strip inside sidebar: vertical Power bar
        var powerCol = new VBoxContainer { CustomMinimumSize = new Vector2(44, 0) };
        rootHBox.AddChild(powerCol);

        var pTitle = new Label
        {
            Text = "PWR",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        powerCol.AddChild(pTitle);

        var powerBg = new ColorRect
        {
            Color = new Color(0.12f, 0.12f, 0.14f),
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(18, 0)
        };
        powerCol.AddChild(powerBg);

        _powerFill = new ColorRect
        {
            Name = "PowerFill",
            Color = new Color(0.2f, 0.85f, 0.25f),
            Visible = false,
            AnchorLeft = 0f,
            AnchorRight = 1f,
            AnchorTop = 0.5f,
            AnchorBottom = 1f
        };
        powerBg.AddChild(_powerFill);

        _powerLabel = new Label
        {
            Name = "PowerTotals",
            Text = "Gen 0\nUse 0",
            TooltipText = "Power generated / power used",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _powerLabel.AddThemeFontSizeOverride("font_size", 12);
        powerCol.AddChild(_powerLabel);

        // Main right column: Credits + Tabs + 2-column Build Grid
        var mainCol = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _mainCol = mainCol;
        mainCol.AddThemeConstantOverride("separation", 3);
        _mainScroll = new ScrollContainer { Name = "SidebarScroll", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        rootHBox.AddChild(_mainScroll);
        _mainScroll.AddChild(mainCol);

        _creditsLabel = new Label
        {
            Text = "$ 0",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _creditsLabel.AddThemeFontSizeOverride("font_size", 20);
        mainCol.AddChild(_creditsLabel);

        // A short local-only explanation beside the power strip. Never depends on color.
        // Reserve three lines even when powered: a sale/destruction must not move a card under the mouse.
        _powerWarningSlot = new Control { Name = "PowerWarningSlot", CustomMinimumSize = new Vector2(0, 54),
            SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        mainCol.AddChild(_powerWarningSlot);
        _powerWarning = new Label { Name = "PowerWarning", Visible = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        _powerWarning.AddThemeFontSizeOverride("font_size", 12);
        _powerWarning.AddThemeColorOverride("font_color", new Color("#ffe5a3"));
        _powerWarningSlot.AddChild(_powerWarning);
        _powerWarning.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);


        // Reserve alert text height within each size, so a long alert does not move card hitboxes.
        _mapLabelSlot = new Control { Name = "AttackAlertSlot", CustomMinimumSize = new Vector2(0, 32),
            SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        mainCol.AddChild(_mapLabelSlot);
        _mapLabel = new Label { Name = "AttackAlertLabel", Text = "MINIMAP · click / drag", TooltipText = "Minimap: click or drag.",
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = MouseFilterEnum.Pass };
        _mapLabel.AddThemeFontSizeOverride("font_size", 12);
        _mapLabelSlot.AddChild(_mapLabel);
        _mapLabel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _minimap = new Minimap { Name = "Minimap" };
        _minimap.Initialize(_sim.GetNode<OrthoCamera>("Camera3D"));
        mainCol.AddChild(_minimap);

        _tabGrid = new GridContainer { Name = "ProductionTabs", Columns = 3 };
        _tabGrid.AddThemeConstantOverride("h_separation", 4);
        _tabGrid.AddThemeConstantOverride("v_separation", 4);
        mainCol.AddChild(_tabGrid);

        foreach (var tab in TabOrder)
        {
            var tabBtn = CreateRowButton(TabText(tab, ""), toggle: true);
            // A stable second text line, even at zero state, keeps neighbouring cards in position.
            tabBtn.CustomMinimumSize = new Vector2(0, 38);
            tabBtn.Pressed += () => SwitchTab(tab);
            _tabGrid.AddChild(Explain(tabBtn, () => TabExplanation(tab), () => SwitchTab(tab)));
            _tabButtons[tab] = tabBtn;
        }
        // The sixth (empty) tab-grid cell costs no extra row and cannot push tabs or cards down.
        _idleMinerBtn = CreateRowButton("Miners\n0 idle", toggle: false);
        _idleMinerBtn.Name = "IdleMiners";
        _idleMinerBtn.CustomMinimumSize = new Vector2(0, 38);
        void SelectIdleMiner() => _sim.GetNode<BoxSelector>("BoxSelector").SelectNextIdleMiner();
        _idleMinerBtn.Pressed += SelectIdleMiner;
        _idleMinerFocus = Explain(_idleMinerBtn, () => $"Idle Ore Miners\n{_sim.IdleMinerCount} standing idle. Select and center the next one (I).", SelectIdleMiner);
        _tabGrid.AddChild(_idleMinerFocus);
        _idleMinerFocus.Visible = false;
        SwitchTab(_activeTab);

        _toolGrid = new GridContainer { Name = "SidebarTools", Columns = 3 };
        _toolGrid.AddThemeConstantOverride("h_separation", 4);
        _toolGrid.AddThemeConstantOverride("v_separation", 4);
        mainCol.AddChild(_toolGrid);

        _repairBtn = CreateRowButton("Repair", toggle: true);
        _repairBtn.Pressed += () => ToggleCursorMode(CursorMode.Repair);
        _toolGrid.AddChild(Explain(_repairBtn, () => $"Repair\nRestore your buildings. Full repair costs {_sim.Rules.Base.RepairCostPct}% of construction price.\n{(_sim.CursorMode == CursorMode.Repair ? "Active — select to stop." : "Select to repair.")}", () => ToggleCursorMode(CursorMode.Repair)));

        _sellBtn = CreateRowButton("Sell", toggle: true);
        _sellBtn.Pressed += () => ToggleCursorMode(CursorMode.Sell);
        _toolGrid.AddChild(Explain(_sellBtn, () => $"Sell\nSell your buildings for {_sim.Rules.Base.SellRefundPct}% of construction price.\n{(_sim.CursorMode == CursorMode.Sell ? "Active — select to stop." : "Select to sell.")}", () => ToggleCursorMode(CursorMode.Sell)));

        _primaryBtn = CreateRowButton("Primary", toggle: false);
        _primaryBtn.Pressed += SetSelectedBuildingPrimary;
        _toolGrid.AddChild(Explain(_primaryBtn, () => _sim.SelectedBuilding switch
        {
            { IsProducer: true, IsPrimary: false } => "Primary\nSet the selected producer as primary.",
            { IsProducer: true, IsPrimary: true } => "Primary\nSelected building is already primary.",
            _ => "Primary\nSelect one of your production buildings."
        }, SetSelectedBuildingPrimary));

        _cardScroll = new ScrollContainer
        {
            Name = "ProductionCardScroll",
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FollowFocus = true,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        mainCol.AddChild(_cardScroll);

        _grid = new GridContainer
        {
            Columns = 2,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _grid.AddThemeConstantOverride("h_separation", 4);
        _grid.AddThemeConstantOverride("v_separation", 6);
        _cardScroll.AddChild(_grid);

        _hintLabel = new Label
        {
            CustomMinimumSize = new Vector2(0, 48),
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _hintLabel.AddThemeFontSizeOverride("font_size", 13);
        mainCol.AddChild(_hintLabel);

        // A layout-managed strip, never an overlay over the build grid, minimap, or playfield.
        _tutorialLabel = new Label
        {
            Name = "TutorialHint", AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore, Visible = false
        };
        _tutorialLabel.AddThemeFontSizeOverride("font_size", 13);
        _tutorialLabel.AddThemeColorOverride("font_color", new Color("#f9db8a"));
        mainCol.AddChild(_tutorialLabel);

        _fullScreenBtn = CreateRowButton("Full Screen (F11)", toggle: true);
        _fullScreenBtn.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        _fullScreenBtn.Toggled += _display.SetFullScreen;
        mainCol.AddChild(Explain(_fullScreenBtn, () => "Full Screen\nToggle display mode (F11).\n" + (_display.IsFullScreen ? "Currently full screen." : "Currently windowed."), () => _display.SetFullScreen(!_display.IsFullScreen)));
    }

    public void ApplyTextLayout()
    {
        if (_grid is null) return;
        bool large = TextSizePreferences.Current == UiTextSize.Large;
        // The world camera/hit-test boundary remains 240px. Let production and then the whole
        // sidebar scroll in large mode instead of squeezing/clipping text or shrinking the world.
        _mainScroll.VerticalScrollMode = large ? ScrollContainer.ScrollMode.Auto : ScrollContainer.ScrollMode.Disabled;
        if (!large) _mainScroll.ScrollVertical = 0;
        _tabGrid.Columns = large ? 2 : 3;
        // Keep full tab names. The narrower three-tool row only fits if the
        // actual scaled button minima fit alongside both possible scrollbars.
        _toolGrid.Columns = large && _repairBtn.GetCombinedMinimumSize().X +
            _sellBtn.GetCombinedMinimumSize().X + _primaryBtn.GetCombinedMinimumSize().X + 8 > 166 ? 2 : 3;
        _mainCol.AddThemeConstantOverride("separation", 3);
        foreach (var btn in _tabButtons.Values) btn.CustomMinimumSize = new Vector2(0, large ? 40 : 32);
        _idleMinerBtn.CustomMinimumSize = new Vector2(0, large ? 40 : 32);
        _powerWarningSlot.CustomMinimumSize = new Vector2(0, large ? 92 : 54);
        _mapLabelSlot.CustomMinimumSize = new Vector2(0, large ? 58 : 32);
        _minimap.CustomMinimumSize = new Vector2(0, large ? 110 : 104);
        _grid.Columns = large ? 1 : 2;
        // Two 80px cards plus the inner scrollbar must fit the fixed 240px sidebar.
        _grid.AddThemeConstantOverride("h_separation", large ? 6 : 4);
        _cardScroll.CustomMinimumSize = new Vector2(0, large ? 190 : 0);
        _explanationText.CustomMinimumSize = new Vector2(large ? 320 : 282, 0);
        foreach (var slot in _slotById.Values) ApplyCardTextLayout(slot, large);
    }

    private static void ApplyCardTextLayout(TileSlot slot, bool large)
    {
        slot.Button.CustomMinimumSize = new Vector2(80, large ? 88 : 96);
        slot.LargeContent.Visible = large;
        slot.NormalContent.Visible = !large;
        // Keep the full native button text as the accessible/action label.
        // Both layouts paint independent fixed name, price and icon regions.
        foreach (string color in new[] { "font_color", "font_hover_color", "font_pressed_color",
            "font_hover_pressed_color", "font_focus_color", "font_disabled_color", "font_outline_color" })
            slot.Button.AddThemeColorOverride(color, Colors.Transparent);
        slot.HotkeyBadge.AnchorLeft = slot.HotkeyBadge.AnchorRight = large ? 1 : 0;
        slot.HotkeyBadge.OffsetLeft = large ? -26 : 2;
        slot.HotkeyBadge.OffsetRight = large ? -4 : 19;
        slot.HotkeyBadge.OffsetTop = large ? 52 : 2;
        slot.HotkeyBadge.OffsetBottom = large ? 76 : 20;
        slot.HotkeyLabel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        slot.StatusLabel.AnchorRight = large ? 0 : 1;
        slot.StatusLabel.AnchorBottom = large ? 0 : .25f;
        slot.StatusLabel.OffsetLeft = large ? 0 : 23;
        slot.StatusLabel.OffsetRight = large ? 60 : -2;
        slot.StatusLabel.OffsetTop = large ? 52 : 1;
        slot.StatusLabel.OffsetBottom = large ? 76 : 0;
        slot.StatusLabel.VerticalAlignment = VerticalAlignment.Center;
        slot.Progress.AnchorTop = large ? .9f : 0;
        slot.Progress.OffsetTop = large ? 0 : 90;
    }

    private void SwitchTab(ProductionTab tab)
    {
        _activeTab = tab;
        foreach (var (buttonTab, button) in _tabButtons)
        {
            button.SetPressedNoSignal(buttonTab == tab);
        }
        _lastCatalogKey = string.Empty;
    }

    /// <summary>Small equal-width button that never takes keyboard focus, so Space and arrows stay camera keys.</summary>
    private static Button CreateRowButton(string text, bool toggle)
    {
        var button = new Button
        {
            Text = text,
            ToggleMode = toggle,
            FocusMode = FocusModeEnum.None,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        button.AddThemeFontSizeOverride("font_size", 11);
        return button;
    }

    private void ToggleCursorMode(CursorMode mode) =>
        _sim.SetCursorMode(_sim.CursorMode == mode ? CursorMode.Select : mode);

    private void SetSelectedBuildingPrimary()
    {
        if (_sim.SelectedBuilding is { IsProducer: true, IsPrimary: false } building)
        {
            _sim.SubmitCommand(new SetPrimaryBuildingCommand(SimDriver.LocalPlayerId, building.Id));
        }
    }

    private static string TabText(ProductionTab tab, string state) => $"{tab}\n{(state.Length == 0 ? " " : state)}";

    private static string TabState(PlayerSnapshot? player, ProductionTab tab)
    {
        if (player is null) return "";
        var q = GetQueue(player, tab);
        if (q.ActiveDefId is null) return "";
        if (q.IsReady && tab is ProductionTab.Buildings or ProductionTab.Defenses) return "READY";
        return q.IsPausedNoCredits ? "NO $" : "";
    }

    private string TabExplanation(ProductionTab tab)
    {
        var player = _sim.CurrentSnapshot.ViewerPlayerId == SimDriver.LocalPlayerId
            ? _sim.CurrentSnapshot.GetPlayer(SimDriver.LocalPlayerId) : null;
        string state = TabState(player, tab);
        return $"{tab} · F{Array.IndexOf(TabOrder, tab) + 1}\n{(_activeTab == tab ? "Current production category." : "Show this production category.")}" +
            (state == "READY" ? "\nA completed structure is ready to place." :
                state == "NO $" ? "\nProduction is paused for lack of credits." : "");
    }

    private void UpdateIdleAndTabs(SimSnapshot snap, PlayerSnapshot? player)
    {
        if (ReferenceEquals(_idleTabView, snap)) return;
        _idleTabView = snap;
        int idle = player is null ? 0 : _sim.IdleMinerCount;
        _idleMinerFocus.Visible = idle > 0;
        string idleText = $"Miners\n{idle} idle";
        if (_idleMinerBtn.Text != idleText) _idleMinerBtn.Text = idleText;
        foreach (var (tab, btn) in _tabButtons)
        {
            string state = TabState(player, tab);
            string text = TabText(tab, state);
            if (btn.Text == text) continue;
            btn.Text = text;
        }
    }

    private void UpdateTools()
    {
        _fullScreenBtn.SetPressedNoSignal(_display.IsFullScreen);
        _repairBtn.SetPressedNoSignal(_sim.CursorMode == CursorMode.Repair);
        _sellBtn.SetPressedNoSignal(_sim.CursorMode == CursorMode.Sell);
        _primaryBtn.Disabled = _sim.SelectedBuilding is not { IsProducer: true, IsPrimary: false };
        _hintLabel.Text = DescribeHint();
        // First Shift keeps the one teaching line alongside the actual
        // objectives, not duplicated below the production cards.
        string? tutorial = _sim.CurrentSnapshot.Mission?.MissionId == "first_shift" ? null : _sim.CurrentHint;
        _tutorialLabel.Visible = tutorial is not null;
        _tutorialLabel.Text = tutorial is null ? "" : "HINT  ·  " + tutorial;
    }

    private string DescribeHint()
    {
        if (_sim.PlacingBuildingDefId is not null) return "L-Click: Place | R-Click: Cancel";

        switch (_sim.CursorMode)
        {
            case CursorMode.AttackMove:
                return _sim.IsOnlyAircraftSelected
                    ? "AIR STRIKE: L-Click a target | R-Click: Cancel"
                    : "ATTACK-MOVE: L-Click a destination | R-Click: Cancel";
            case CursorMode.Repair: return "REPAIR: L-Click your buildings | R-Click: Done";
            case CursorMode.Sell: return "SELL: L-Click your buildings | R-Click: Done";
        }

        if (_sim.SelectedBuilding is { } building)
        {
            string name = _sim.Rules.GetBuilding(building.DefId).DisplayName;
            return building.IsProducer && !_sim.Rules.GetBuilding(building.DefId).IsAirfield
                ? $"{name} | L-Click: Set rally point | R-Click: Deselect"
                : name;
        }

        if (_sim.IsOnlyAircraftSelected)
        {
            var jets = _sim.SelectedUnits.Select(u => u.Aircraft!).ToArray();
            string state = jets.Length == 1 ? DescribeJet(jets[0]) : $"{jets.Count(j => j.Ammo == j.MaxAmmo)} of {jets.Length} jets armed";
            string click = _sim.HoveredClick?.Action switch
            {
                ClickAction.Attack => "Bomb this enemy",
                ClickAction.Bomb => "Bomb here",
                ClickAction.ReturnToBase => "Return to base (A: Bomb anyway)",
                ClickAction.SelectUnit or ClickAction.SelectBuilding => "Select this instead",
                _ => "Bomb ground or enemy"
            };
            return $"{state} | L-Click: {click} | S: Return to base";
        }

        if (_activeTab == ProductionTab.Aircraft && _sim.CurrentSnapshot.GetPlayer(SimDriver.LocalPlayerId) is { } player)
        {
            string pads = $"Pads in use: {player.AircraftCount}/{player.AircraftPads}";
            return player.AircraftCount + QueuedCount(player.AircraftQueue) >= player.AircraftPads
                ? $"{pads} | Build another Airfield for more jets"
                : pads;
        }

        return _sim.SelectedUnitIds.Count > 0
            ? $"{_sim.SelectedUnitIds.Count} selected | L-Click: Move/Attack | R-Click: Deselect | A: Attack-move | S: Stop"
            : "L-Click: Build/Place | R-Click: Cancel | F10: Free or trap the mouse";
    }

    private static int QueuedCount(ProductionQueueSnapshot queue) =>
        queue.QueuedDefIds.Count + (queue.ActiveDefId is null ? 0 : 1);

    private static string DescribeJet(AircraftSnapshot jet) => jet.Phase switch
    {
        AircraftPhase.Parked when jet.Ammo < jet.MaxAmmo => $"Rearming {jet.Ammo}/{jet.MaxAmmo}",
        AircraftPhase.Parked => "Ready",
        AircraftPhase.TakingOff => "Taking off",
        AircraftPhase.Inbound => "Inbound",
        AircraftPhase.BombRun => "Bombing",
        AircraftPhase.Holding => "NO PAD: build an Airfield",
        _ => "Returning to base"
    };

    private static ProductionQueueSnapshot GetQueue(PlayerSnapshot player, ProductionTab tab) => tab switch
    {
        ProductionTab.Buildings => player.BuildingQueue,
        ProductionTab.Defenses => player.DefenseQueue,
        ProductionTab.Infantry => player.InfantryQueue,
        ProductionTab.Aircraft => player.AircraftQueue,
        _ => player.VehicleQueue
    };

    public override void _Process(double delta)
    {
        var snap = _sim.CurrentSnapshot;
        _minimap.SetSnapshot(snap, _sim.AttackAlerts);
        string? alert = _sim.AttackAlerts.CurrentText(snap.CurrentTick);
        string mapText = alert ?? "MINIMAP · click / drag";
        if (_mapLabel.Text != mapText)
        {
            _mapLabel.Text = mapText;
            _mapLabel.TooltipText = alert is null ? "Minimap: click or drag." : alert + " — L to go there";
            if (alert is null) _mapLabel.RemoveThemeColorOverride("font_color");
            else _mapLabel.AddThemeColorOverride("font_color", new Color("#ffbf54"));
        }
        var player = snap.GetPlayer(SimDriver.LocalPlayerId);
        UpdateIdleAndTabs(snap, snap.ViewerPlayerId == SimDriver.LocalPlayerId ? player : null);
        if (player is null)
        {
            UpdatePowerWarning(0);
            return;
        }

        UpdatePowerWarning(snap.ViewerPlayerId == SimDriver.LocalPlayerId && player.IsLowPower
            ? Mathf.Max(0, player.PowerConsumed - player.PowerProduced) : 0);
        _creditsLabel.Text = $"$ {player.Credits}";
        UpdatePowerBar(player);
        UpdateTools();

        var items = RefreshCatalog(player);
        ProductionQueueSnapshot queue = GetQueue(player, _activeTab);

        foreach (var item in items)
        {
            var slot = _slotById[item.DefId];
            slot.HintHighlight.Visible = _sim.HintBuildingCard == slot.DefId;
            slot.Button.SelfModulate = item.IsUnlocked ? Colors.White : new Color(.58f, .62f, .65f);
            slot.LargeContent.Modulate = slot.Button.SelfModulate;
            slot.NormalContent.Modulate = slot.Button.SelfModulate;
            bool isActive = queue.ActiveDefId == slot.DefId;
            int queuedCount = queue.QueuedDefIds.Count(id => id == slot.DefId);

            if (isActive)
            {
                slot.Progress.Visible = true;
                slot.Progress.Value = queue.ProgressPct;
                if (queue.IsReady)
                {
                    slot.StatusLabel.Text = "READY";
                    slot.StatusLabel.Modulate = new Color(0.25f, 1f, 0.35f);
                }
                else if (queue.IsWaitingForPad)
                {
                    slot.StatusLabel.Text = "NO PAD";
                    slot.StatusLabel.Modulate = new Color(1f, 0.75f, 0.25f);
                }
                else if (queue.IsPausedNoCredits)
                {
                    slot.StatusLabel.Text = "NO $";
                    slot.StatusLabel.Modulate = new Color(1f, 0.3f, 0.3f);
                }
                else
                {
                    slot.StatusLabel.Text = $"{queue.ProgressPct}%";
                    slot.StatusLabel.Modulate = Colors.White;
                }
            }
            else if (queuedCount > 0)
            {
                slot.Progress.Visible = false;
                slot.StatusLabel.Text = $"x{queuedCount}";
                slot.StatusLabel.Modulate = new Color(0.8f, 0.9f, 1f);
            }
            else
            {
                slot.Progress.Visible = false;
                slot.StatusLabel.Text = item.IsUnlocked ? string.Empty : "LOCKED";
                slot.StatusLabel.Modulate = item.IsUnlocked ? Colors.White : new Color(1f, .8f, .5f);
            }
        }
        RefreshExplanation();
    }

    // The early-tech path comes first, independent of current unlocks. Any future catalog
    // entry follows the known entries in stable ordinal ID order. Core retains its own order.
    internal static int CardPriority(string id) => id switch
    {
        "power_plant" or "pillbox" or "infantry" or "harvester" or "bomber" => 0,
        "refinery" or "gun_turret" or "rocket_infantry" or "light_tank" => 1,
        "barracks" or "flak_turret" or "heavy_tank" => 2,
        "war_factory" => 3,
        "airfield" => 4,
        _ => int.MaxValue
    };

    // Use the same fixed ordering for visible wrappers, badges and shortcut activation.
    // Updating synchronously also handles a tab key followed by a card key before the next frame.
    private TechItemSnapshot[] RefreshCatalog(PlayerSnapshot player)
    {
        if (ReferenceEquals(_catalogPlayer, player) && _catalogTab == _activeTab && _lastCatalogKey.Length > 0)
            return _orderedCatalog;
        var catalog = player.AvailableBuildings.Concat(player.AvailableUnits).Where(i => i.Tab == _activeTab).ToArray();
        var items = catalog.OrderBy(i => CardPriority(i.DefId)).ThenBy(i => i.DefId, StringComparer.Ordinal).ToArray();
        string catalogKey = $"{_activeTab}:{string.Join(",", catalog.Select(i => i.DefId))}";
        if (catalogKey != _lastCatalogKey)
        {
            RebuildBuildGrid(items);
            _lastCatalogKey = catalogKey;
        }
        for (int index = 0; index < items.Length; index++)
        {
            var slot = _slotById[items[index].DefId];
            var control = slot.Button.GetParent();
            if (control.GetIndex() != index) _grid.MoveChild(control, index);
            bool keyed = index < CardKeys.Length;
            slot.HotkeyBadge.Visible = keyed;
            string badge = keyed ? CardKeyText[index] : "";
            if (slot.HotkeyLabel.Text != badge) slot.HotkeyLabel.Text = badge;
        }
        _catalogPlayer = player;
        _catalogTab = _activeTab;
        _orderedCatalog = items;
        return items;
    }

    public bool TryHandleProductionHotkey(InputEventKey key)
    {
        if (!key.Pressed || key.Echo || key.CtrlPressed || key.AltPressed || key.MetaPressed ||
            GetTree().Paused || !IsVisibleInTree() || _sim.GetNode<PauseOverlay>("PauseOverlay").Visible ||
            _sim.CurrentSnapshot.Match.Phase == MatchPhase.Ended)
            return false;
        // KeyLabel is the printed label in the current keyboard layout, not the physical
        // US-QWERTY location. A synthetic event may only supply Keycode.
        Key printed = key.KeyLabel != Key.None ? key.KeyLabel : key.Keycode;
        int tab = Array.IndexOf(TabKeys, printed);
        int card = Array.IndexOf(CardKeys, printed);
        bool nextProducer = printed == Key.H && !key.ShiftPressed;
        if ((tab < 0 || key.ShiftPressed) && card < 0 && !nextProducer) return false;
        var view = _sim.CurrentSnapshot;
        var player = view.ViewerPlayerId == SimDriver.LocalPlayerId ? view.GetPlayer(SimDriver.LocalPlayerId) : null;
        if (player is null || player.IsDefeated) return true;
        if (tab >= 0 && !key.ShiftPressed)
        {
            SwitchTab(TabOrder[tab]);
            RefreshCatalog(player);
            return true;
        }
        if (nextProducer)
        {
            _sim.GetNode<BoxSelector>("BoxSelector").SelectNextProductionBuilding();
            return true;
        }
        var items = RefreshCatalog(player);
        if (card < 0 || card >= items.Length) return true;
        var item = items[card];
        int repeat = key.ShiftPressed && item.Tab is not (ProductionTab.Buildings or ProductionTab.Defenses) ? 5 : 1;
        for (int i = 0; i < repeat; i++) ActivateTile(item.DefId, MouseButton.Left);
        return true;
    }

    private void UpdatePowerWarning(int shortfall)
    {
        if (shortfall == _lastPowerShortfall) return;
        _lastPowerShortfall = shortfall;
        _powerWarning.Visible = shortfall > 0;
        _powerWarning.Text = shortfall > 0
            ? $"Power short {shortfall} · Base build speed {_sim.Rules.Sim.LowPowerBuildSpeedPct}% · Powered defenses off"
            : string.Empty;
    }

    private void UpdatePowerBar(PlayerSnapshot player)
    {
        int maxScale = Mathf.Max(100, Mathf.Max(player.PowerProduced, player.PowerConsumed));
        float ratio = player.PowerProduced > 0
            ? Mathf.Clamp((float)(player.PowerProduced - player.PowerConsumed) / maxScale + 0.5f, 0.08f, 1f)
            : (player.PowerConsumed > 0 ? 0.08f : 0.5f);

        if (player.IsLowPower)
        {
            _powerFill.Color = new Color(0.92f, 0.2f, 0.2f);
            ratio = 0.2f;
        }
        else if (player.PowerProduced - player.PowerConsumed <= 25 && player.PowerConsumed > 0)
        {
            _powerFill.Color = new Color(0.95f, 0.82f, 0.18f);
        }
        else
        {
            _powerFill.Color = new Color(0.2f, 0.88f, 0.28f);
        }

        // A surplus bar is meaningful only when power is actually generated
        // or consumed. No-capacity (0/0) is neither surplus nor low power.
        _powerFill.Visible = player.PowerProduced != 0 || player.PowerConsumed != 0;
        _powerFill.AnchorTop = 1f - ratio;
        _powerLabel.Text = $"Gen {player.PowerProduced}\nUse {player.PowerConsumed}";
    }

    private void RebuildBuildGrid(IReadOnlyList<TechItemSnapshot> items)
    {
        foreach (Node child in _grid.GetChildren())
        {
            _grid.RemoveChild(child);
            child.QueueFree();
        }
        _slotById.Clear();
        if (_hoveredExplanation is { } hovered && hovered.Focus.IsQueuedForDeletion()) _hoveredExplanation = null;
        if (_focusedExplanation is { } focused && focused.Focus.IsQueuedForDeletion()) _focusedExplanation = null;

        foreach (var item in items)
        {
            var btn = new Button
            {
                CustomMinimumSize = new Vector2(80, 96),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                FocusMode = FocusModeEnum.None,
                Text = $"{item.DisplayName}\n${item.Cost}"
            };

            var texture = ModelLibrary.Icon(item.DefId);
            var normalContent = new Control { Name = "NormalCardContent", MouseFilter = MouseFilterEnum.Ignore };
            btn.AddChild(normalContent);
            normalContent.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            var normalIcon = new TextureRect { Name = "NormalCardIcon", Texture = texture,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = MouseFilterEnum.Ignore, AnchorLeft = .5f, AnchorRight = .5f,
                OffsetLeft = -23, OffsetRight = 23, OffsetTop = 2, OffsetBottom = 31 };
            normalContent.AddChild(normalIcon);
            var normalName = new Label { Name = "NormalCardName", Text = item.DisplayName,
                AutowrapMode = TextServer.AutowrapMode.WordSmart, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore,
                AnchorRight = 1, OffsetLeft = 2, OffsetRight = -2, OffsetTop = 32, OffsetBottom = 72 };
            normalName.AddThemeFontSizeOverride("font_size", 13);
            normalContent.AddChild(normalName);
            var normalPrice = new Label { Name = "NormalCardPrice", Text = "$" + item.Cost,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = MouseFilterEnum.Ignore, AnchorRight = 1,
                OffsetLeft = 2, OffsetRight = -2, OffsetTop = 72, OffsetBottom = 90 };
            normalPrice.AddThemeFontSizeOverride("font_size", 13);
            normalContent.AddChild(normalPrice);

            // Large mode gets an explicit compact, sideways layout. All
            // presentation children ignore input; the original button remains
            // the single click/focus/action target for either text size.
            var largeContent = new Control { Name = "LargeCardContent", Visible = false,
                MouseFilter = MouseFilterEnum.Ignore };
            btn.AddChild(largeContent);
            largeContent.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            var largeIcon = new TextureRect { Name = "LargeCardIcon", Texture = texture,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = MouseFilterEnum.Ignore, Position = new Vector2(4, 4), Size = new Vector2(49, 46) };
            largeContent.AddChild(largeIcon);
            var largeName = new Label { Name = "LargeCardName", Text = item.DisplayName,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = MouseFilterEnum.Ignore, AnchorRight = 1,
                OffsetLeft = 58, OffsetRight = -4, OffsetTop = 1, OffsetBottom = 51 };
            largeName.AddThemeFontSizeOverride("font_size", 13);
            largeContent.AddChild(largeName);
            var largePrice = new Label { Name = "LargeCardPrice", Text = $"${item.Cost}",
                VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = MouseFilterEnum.Ignore, AnchorRight = 1,
                OffsetLeft = 64, OffsetRight = -30, OffsetTop = 52, OffsetBottom = 76 };
            largePrice.AddThemeFontSizeOverride("font_size", 13);
            largeContent.AddChild(largePrice);

            var progress = new ProgressBar
            {
                MinValue = 0,
                MaxValue = 100,
                ShowPercentage = false,
                Visible = false,
                MouseFilter = MouseFilterEnum.Ignore,
                AnchorLeft = 0f,
                AnchorRight = 1f,
                AnchorTop = 0.82f,
                AnchorBottom = 1f
            };
            btn.AddChild(progress);
            btn.AddThemeFontSizeOverride("font_size", 13);

            var statusLabel = new Label
            {
                Name = "CardStatus",
                Text = string.Empty,
                HorizontalAlignment = HorizontalAlignment.Center,
                MouseFilter = MouseFilterEnum.Ignore,
                AnchorLeft = 0f,
                AnchorRight = 1f,
                AnchorTop = 0f,
                AnchorBottom = 0.25f
            };
            statusLabel.AddThemeFontSizeOverride("font_size", 11);
            statusLabel.AddThemeConstantOverride("outline_size", 2);
            statusLabel.AddThemeColorOverride("font_outline_color", Colors.Black);
            btn.AddChild(statusLabel);

            var badge = new Panel { Name = "CardHotkey", Position = new Vector2(2, 2), Size = new Vector2(17, 18),
                MouseFilter = MouseFilterEnum.Ignore, Visible = false };
            badge.AddThemeStyleboxOverride("panel", new StyleBoxFlat
            {
                BgColor = new Color("#16232df5"), BorderColor = new Color("#89a7b5"),
                BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1
            });
            var hotkeyLabel = new Label { Name = "Key", HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
            hotkeyLabel.AddThemeFontSizeOverride("font_size", 12);
            badge.AddChild(hotkeyLabel);
            hotkeyLabel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            btn.AddChild(badge);

            // A transparent outline outside the icon/text; never intercept
            // mouse input, never force a tab or alter production eligibility.
            var highlight = new Panel
            {
                Name = "TutorialHighlight",
                MouseFilter = MouseFilterEnum.Ignore,
                Visible = false
            };
            highlight.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            highlight.AddThemeStyleboxOverride("panel", new StyleBoxFlat
            {
                BgColor = Colors.Transparent,
                BorderColor = new Color("#f9db8a"),
                BorderWidthLeft = 2, BorderWidthRight = 2,
                BorderWidthTop = 2, BorderWidthBottom = 2
            });
            btn.AddChild(highlight);

            string defId = item.DefId;
            btn.GuiInput += (@event) => OnTileGuiInput(@event, defId);

            string description = SidebarCardInfo.Description(_sim.Rules, item);
            _grid.AddChild(Explain(btn, () => ExplainCard(defId, description), () => ActivateTile(defId, MouseButton.Left)));
            var slot = new TileSlot
            {
                Button = btn,
                Progress = progress,
                StatusLabel = statusLabel,
                HintHighlight = highlight,
                HotkeyBadge = badge,
                HotkeyLabel = hotkeyLabel,
                LargeContent = largeContent,
                NormalContent = normalContent,
                DefId = defId
            };
            _slotById.Add(defId, slot);
            TextSizePreferences.ApplyTree(btn);
            ApplyCardTextLayout(slot, TextSizePreferences.Current == UiTextSize.Large);
        }
    }

    private void OnTileGuiInput(InputEvent @event, string defId)
    {
        if (@event is not InputEventMouseButton mb || !mb.Pressed)
        {
            return;
        }

        ActivateTile(defId, mb.ButtonIndex);
    }

    private void ActivateTile(string defId, MouseButton button)
    {
        var player = _sim.CurrentSnapshot.GetPlayer(SimDriver.LocalPlayerId);
        if (player is null) return;

        if (button == MouseButton.Left)
        {
            var item = player.AvailableBuildings.Concat(player.AvailableUnits).FirstOrDefault(i => i.DefId == defId);
            if (item is not { IsUnlocked: true }) return;
            ProductionQueueSnapshot queue = GetQueue(player, _activeTab);
            if (_activeTab is ProductionTab.Buildings or ProductionTab.Defenses &&
                queue.IsReady &&
                queue.ActiveDefId == defId)
            {
                _sim.BeginPlacementMode(defId);
                return;
            }

            _sim.SubmitCommand(new QueueBuildCommand(SimDriver.LocalPlayerId, defId));
        }
        else if (button == MouseButton.Right)
        {
            if (_sim.PlacingBuildingDefId == defId)
            {
                _sim.CancelPlacementMode();
            }
            _sim.SubmitCommand(new CancelBuildCommand(SimDriver.LocalPlayerId, defId));
        }
    }
}
