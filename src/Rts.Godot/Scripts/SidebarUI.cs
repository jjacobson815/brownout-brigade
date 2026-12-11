using Godot;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>
/// Fixed right-hand RA2-style sidebar (~240px wide): Credits, vertical Power bar,
/// Buildings/Vehicles tabs, build progress/READY tiles, and right-click cancel.
/// </summary>
public partial class SidebarUI : PanelContainer
{
    private sealed class TileSlot
    {
        public required Button Button { get; init; }
        public required ProgressBar Progress { get; init; }
        public required Label StatusLabel { get; init; }
        public required string DefId { get; init; }
    }

    private SimDriver _sim = null!;
    private ProductionTab _activeTab = ProductionTab.Buildings;

    private Label _creditsLabel = null!;
    private Label _powerLabel = null!;
    private ColorRect _powerFill = null!;
    private Button _buildingsTabBtn = null!;
    private Button _vehiclesTabBtn = null!;
    private GridContainer _grid = null!;
    private Label _hintLabel = null!;

    private readonly List<TileSlot> _slots = new();
    private string _lastCatalogKey = string.Empty;

    public override void _Ready()
    {
        _sim = GetTree().Root.GetNode<SimDriver>("Main");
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
            Color = new Color(0.2f, 0.85f, 0.25f),
            AnchorLeft = 0f,
            AnchorRight = 1f,
            AnchorTop = 0.5f,
            AnchorBottom = 1f
        };
        powerBg.AddChild(_powerFill);

        _powerLabel = new Label
        {
            Text = "0/0",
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

        var tabRow = new HBoxContainer();
        tabRow.AddThemeConstantOverride("separation", 4);
        mainCol.AddChild(tabRow);

        _buildingsTabBtn = new Button
        {
            Text = "Buildings",
            ToggleMode = true,
            ButtonPressed = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _buildingsTabBtn.Pressed += () => SwitchTab(ProductionTab.Buildings);
        tabRow.AddChild(_buildingsTabBtn);

        _vehiclesTabBtn = new Button
        {
            Text = "Vehicles",
            ToggleMode = true,
            ButtonPressed = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _vehiclesTabBtn.Pressed += () => SwitchTab(ProductionTab.Vehicles);
        tabRow.AddChild(_vehiclesTabBtn);

        var scroll = new ScrollContainer
        {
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
            Text = "L-Click: Build/Place | R-Click: Cancel",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _hintLabel.AddThemeFontSizeOverride("font_size", 11);
        mainCol.AddChild(_hintLabel);
    }

    private void SwitchTab(ProductionTab tab)
    {
        _activeTab = tab;
        _buildingsTabBtn.ButtonPressed = tab == ProductionTab.Buildings;
        _vehiclesTabBtn.ButtonPressed = tab == ProductionTab.Vehicles;
        _lastCatalogKey = string.Empty;
    }

    public override void _Process(double delta)
    {
        var snap = _sim.CurrentSnapshot;
        var player = snap.GetPlayer(SimDriver.LocalPlayerId);
        if (player is null) return;

        _creditsLabel.Text = $"$ {player.Credits}";
        UpdatePowerBar(player);

        IReadOnlyList<TechItemSnapshot> items = _activeTab == ProductionTab.Buildings
            ? player.AvailableBuildings
            : player.AvailableUnits;

        string catalogKey = $"{_activeTab}:{string.Join(",", items.Where(i => i.IsUnlocked).Select(i => i.DefId))}";
        if (catalogKey != _lastCatalogKey)
        {
            RebuildBuildGrid(items);
            _lastCatalogKey = catalogKey;
        }

        ProductionQueueSnapshot queue = _activeTab == ProductionTab.Buildings
            ? player.BuildingQueue
            : player.VehicleQueue;

        foreach (var slot in _slots)
        {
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

        _powerFill.AnchorTop = 1f - ratio;
        _powerLabel.Text = $"{player.PowerProduced}/{player.PowerConsumed}";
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
                CustomMinimumSize = new Vector2(88, 72),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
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

            var statusLabel = new Label
            {
                Text = string.Empty,
                HorizontalAlignment = HorizontalAlignment.Center,
                MouseFilter = MouseFilterEnum.Ignore,
                AnchorLeft = 0f,
                AnchorRight = 1f,
                AnchorTop = 0.04f,
                AnchorBottom = 0.35f
            };
            statusLabel.AddThemeFontSizeOverride("font_size", 11);
            btn.AddChild(statusLabel);

            string defId = item.DefId;
            btn.GuiInput += (@event) => OnTileGuiInput(@event, defId);

            _grid.AddChild(btn);
            _slots.Add(new TileSlot
            {
                Button = btn,
                Progress = progress,
                StatusLabel = statusLabel,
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
            if (_activeTab == ProductionTab.Buildings &&
                player.BuildingQueue.IsReady &&
                player.BuildingQueue.ActiveDefId == defId)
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
