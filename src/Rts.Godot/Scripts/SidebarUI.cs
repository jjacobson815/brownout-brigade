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
        public required string DefId { get; init; }
    }

    private SimDriver _sim = null!;
    private ProductionTab _activeTab = ProductionTab.Buildings;

    private Minimap _minimap = null!;
    private Label _mapLabel = null!;
    private Label _creditsLabel = null!;
    private Label _powerLabel = null!;
    private ColorRect _powerFill = null!;
    private readonly Dictionary<ProductionTab, Button> _tabButtons = new();
    private Button _repairBtn = null!;
    private Button _sellBtn = null!;
    private Button _primaryBtn = null!;
    private Button _fullScreenBtn = null!;
    private DisplaySettings _display = null!;
    private GridContainer _grid = null!;
    private Label _hintLabel = null!;
    private Label _tutorialLabel = null!;

    private readonly List<TileSlot> _slots = new();
    private string _lastCatalogKey = string.Empty;

    public override void _Ready()
    {
        _sim = GetTree().Root.GetNode<SimDriver>("Main");
        _display = _sim.GetNode<DisplaySettings>("DisplaySettings");
        BuildLayout();
    }

    private void BuildLayout()
    {
        var rootHBox = new HBoxContainer();
        rootHBox.SetAnchorsPreset(LayoutPreset.FullRect);
        rootHBox.AddThemeConstantOverride("separation", 8);
        AddChild(rootHBox);

        // Left strip inside sidebar: vertical Power bar
        var powerCol = new VBoxContainer { CustomMinimumSize = new Vector2(28, 0) };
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
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _powerLabel.AddThemeFontSizeOverride("font_size", 11);
        powerCol.AddChild(_powerLabel);

        // Main right column: Credits + Tabs + 2-column Build Grid
        var mainCol = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        mainCol.AddThemeConstantOverride("separation", 6);
        rootHBox.AddChild(mainCol);

        _creditsLabel = new Label
        {
            Text = "$ 0",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _creditsLabel.AddThemeFontSizeOverride("font_size", 20);
        mainCol.AddChild(_creditsLabel);

        _mapLabel = new Label { Name = "AttackAlertLabel", Text = "MINIMAP · click / drag",
            HorizontalAlignment = HorizontalAlignment.Center, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        _mapLabel.AddThemeFontSizeOverride("font_size", 11);
        mainCol.AddChild(_mapLabel);
        _minimap = new Minimap { Name = "Minimap" };
        _minimap.Initialize(_sim.GetNode<OrthoCamera>("Camera3D"));
        mainCol.AddChild(_minimap);

        var tabGrid = new GridContainer { Columns = 3 };
        tabGrid.AddThemeConstantOverride("h_separation", 4);
        tabGrid.AddThemeConstantOverride("v_separation", 4);
        mainCol.AddChild(tabGrid);

        foreach (var tab in new[]
        {
            ProductionTab.Buildings,
            ProductionTab.Defenses,
            ProductionTab.Infantry,
            ProductionTab.Vehicles,
            ProductionTab.Aircraft
        })
        {
            var tabBtn = CreateRowButton(tab.ToString(), toggle: true);
            tabBtn.Pressed += () => SwitchTab(tab);
            tabGrid.AddChild(tabBtn);
            _tabButtons[tab] = tabBtn;
        }
        SwitchTab(_activeTab);

        var toolRow = new HBoxContainer();
        toolRow.AddThemeConstantOverride("separation", 4);
        mainCol.AddChild(toolRow);

        _repairBtn = CreateRowButton("Repair", toggle: true);
        _repairBtn.Pressed += () => ToggleCursorMode(CursorMode.Repair);
        toolRow.AddChild(_repairBtn);

        _sellBtn = CreateRowButton("Sell", toggle: true);
        _sellBtn.Pressed += () => ToggleCursorMode(CursorMode.Sell);
        toolRow.AddChild(_sellBtn);

        _primaryBtn = CreateRowButton("Primary", toggle: false);
        _primaryBtn.Pressed += SetSelectedBuildingPrimary;
        toolRow.AddChild(_primaryBtn);

        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        mainCol.AddChild(scroll);

        _grid = new GridContainer
        {
            Columns = 2,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _grid.AddThemeConstantOverride("h_separation", 6);
        _grid.AddThemeConstantOverride("v_separation", 6);
        scroll.AddChild(_grid);

        _hintLabel = new Label
        {
            CustomMinimumSize = new Vector2(0, 48),
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _hintLabel.AddThemeFontSizeOverride("font_size", 11);
        mainCol.AddChild(_hintLabel);

        // A layout-managed strip, never an overlay over the build grid, minimap, or playfield.
        _tutorialLabel = new Label
        {
            Name = "TutorialHint", AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore, Visible = false
        };
        _tutorialLabel.AddThemeFontSizeOverride("font_size", 12);
        _tutorialLabel.AddThemeColorOverride("font_color", new Color("#f9db8a"));
        mainCol.AddChild(_tutorialLabel);

        _fullScreenBtn = CreateRowButton("Full Screen (F11)", toggle: true);
        _fullScreenBtn.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        _fullScreenBtn.Toggled += _display.SetFullScreen;
        mainCol.AddChild(_fullScreenBtn);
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
        if (_sim.SelectedBuilding is { IsProducer: true } building)
        {
            _sim.SubmitCommand(new SetPrimaryBuildingCommand(SimDriver.LocalPlayerId, building.Id));
        }
    }

    private void UpdateTools()
    {
        _fullScreenBtn.SetPressedNoSignal(_display.IsFullScreen);
        _repairBtn.SetPressedNoSignal(_sim.CursorMode == CursorMode.Repair);
        _sellBtn.SetPressedNoSignal(_sim.CursorMode == CursorMode.Sell);
        _primaryBtn.Disabled = _sim.SelectedBuilding is not { IsProducer: true, IsPrimary: false };
        _hintLabel.Text = DescribeHint();
        string? tutorial = _sim.CurrentHint;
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
        if (player is null) return;

        _creditsLabel.Text = $"$ {player.Credits}";
        UpdatePowerBar(player);
        UpdateTools();

        TechItemSnapshot[] items = player.AvailableBuildings
            .Concat(player.AvailableUnits)
            .Where(i => i.Tab == _activeTab)
            .ToArray();

        string catalogKey = $"{_activeTab}:{string.Join(",", items.Where(i => i.IsUnlocked).Select(i => i.DefId))}";
        if (catalogKey != _lastCatalogKey)
        {
            RebuildBuildGrid(items);
            _lastCatalogKey = catalogKey;
        }

        ProductionQueueSnapshot queue = GetQueue(player, _activeTab);

        foreach (var slot in _slots)
        {
            slot.HintHighlight.Visible = _sim.HintBuildingCard == slot.DefId;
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
                slot.StatusLabel.Text = string.Empty;
            }
        }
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
            child.QueueFree();
        }
        _slots.Clear();

        foreach (var item in items)
        {
            if (!item.IsUnlocked) continue;

            var btn = new Button
            {
                CustomMinimumSize = new Vector2(80, 124),
                Icon = ModelLibrary.Icon(item.DefId),
                ExpandIcon = true,
                IconAlignment = HorizontalAlignment.Center,
                VerticalIconAlignment = VerticalAlignment.Top,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                FocusMode = FocusModeEnum.None,
                Text = $"{item.DisplayName}\n${item.Cost}"
            };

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
            btn.AddThemeFontSizeOverride("font_size", 12);

            var statusLabel = new Label
            {
                Text = string.Empty,
                HorizontalAlignment = HorizontalAlignment.Center,
                MouseFilter = MouseFilterEnum.Ignore,
                AnchorLeft = 0f,
                AnchorRight = 1f,
                AnchorTop = 0f,
                AnchorBottom = 0.25f
            };
            statusLabel.AddThemeFontSizeOverride("font_size", 11);
            statusLabel.AddThemeConstantOverride("outline_size", 6);
            statusLabel.AddThemeColorOverride("font_outline_color", Colors.Black);
            btn.AddChild(statusLabel);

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

            _grid.AddChild(btn);
            _slots.Add(new TileSlot
            {
                Button = btn,
                Progress = progress,
                StatusLabel = statusLabel,
                HintHighlight = highlight,
                DefId = defId
            });
        }
    }

    private void OnTileGuiInput(InputEvent @event, string defId)
    {
        if (@event is not InputEventMouseButton mb || !mb.Pressed)
        {
            return;
        }

        var player = _sim.CurrentSnapshot.GetPlayer(SimDriver.LocalPlayerId);
        if (player is null) return;

        if (mb.ButtonIndex == MouseButton.Left)
        {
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
        else if (mb.ButtonIndex == MouseButton.Right)
        {
            if (_sim.PlacingBuildingDefId == defId)
            {
                _sim.CancelPlacementMode();
            }
            _sim.SubmitCommand(new CancelBuildCommand(SimDriver.LocalPlayerId, defId));
        }
    }
}
