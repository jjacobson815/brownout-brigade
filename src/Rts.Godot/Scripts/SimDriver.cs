using Godot;
using Rts.Core.Math;
using Rts.Core.Replay;
using Rts.Core.Missions;
using Rts.Core.World;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Rts.Core.Vision;

namespace Rts.GodotApp;

/// <summary>
/// What the next left-click on the playfield does. Building placement is tracked separately.
/// </summary>
public enum CursorMode
{
    Select,
    AttackMove,
    Repair,
    Sell
}

/// <summary>What a left-click on the playfield means for the current selection, while no tool is active.</summary>
public enum ClickAction
{
    Deselect,
    SelectUnit,
    SelectBuilding,
    Move,
    Attack,
    Bomb,
    ReturnToBase,
    SetRallyPoint
}

/// <summary>A click on a ground point. <paramref name="EntityId"/> is what it selects or attacks, or 0.</summary>
public readonly record struct ClickIntent(ClickAction Action, Vector3 Point, int EntityId = 0);

/// <summary>
/// Thin Godot view/input adapter that drives SimWorld at a fixed 20 Hz tick,
/// interpolates unit transforms, and renders 3D models from the local player's fog-filtered SimSnapshot.
/// </summary>
public partial class SimDriver : Node3D
{
    public const int LocalPlayerId = 1;

    // Long enough to start above every building; only the part above the ground matters.
    private const float PickRayLength = 50f;
    private const float UnitPickSlack = 0.15f;

    // How far from a small moving unit a click still means it. The pixel limits keep units clickable when zoomed out.
    private const float NearPickTiles = 0.6f;
    private const float MinNearPickPx = 18f;
    private const float MinDirectPickPx = 8f;

    private static readonly Color SelectionColor = new(0.2f, 1f, 0.3f);
    private static readonly Color ToolTargetColor = new(1f, 0.55f, 0.1f);

    private sealed class BuildingVisual
    {
        public required Node3D Root { get; init; }
        public required Node3D Model { get; init; }
        public required float Height { get; init; }
        public required MeshInstance3D HpBackground { get; init; }
        public required MeshInstance3D HpFill { get; init; }
        public required StandardMaterial3D HpMaterial { get; init; }
        public required MeshInstance3D SelectionPlate { get; init; }
        public required StandardMaterial3D SelectionMaterial { get; init; }
        public required Label3D StatusLabel { get; init; }

        /// <summary>The solid parts of the model with their collision shapes, for mouse picking.</summary>
        public required IReadOnlyList<(MeshInstance3D Part, TriangleMesh Shape)> PickShapes { get; init; }
        public Node3D? Turret { get; init; }
        public Node3D? Barrel { get; init; }
        public Vector3 BarrelRest { get; init; }
        public required IReadOnlyList<Node3D> Muzzles { get; init; }
        public Node3D? Radar { get; init; }
        public float Recoil { get; set; }
        public float SmokeTimer { get; set; }
    }

    private RulesDatabase _rules = null!;
    private SimWorld _world = null!;
    private MatchStatsRecorder _matchRecorder = null!;
    private MatchSaveSession _saveSession = null!;
    private bool _completedSlotHandled;
    private SkirmishLaunch.ReplayRequest? _replay;
    private VisibilitySnapshot? _replayVisibility;
    private bool _leavingReplay;
    public bool IsWatchingReplay => _replay is not null;
    public bool IsReturningResult { get; private set; }
    public bool ReplayPaused { get; private set; }
    public bool ReplayFinished => _replay?.Playback.Finished == true;
    public bool ReplayFailed { get; private set; }
    public int ReplayTotalTicks => _replay?.Playback.TotalTicks ?? 0;
    public SkirmishChoice MatchChoice { get; private set; } = null!;
    public MissionDefinition? NextMission { get; private set; }
    public ulong MatchSeed { get; private set; }
    private SimSnapshot _snapshot = null!;
    private double _accumulator;
    private double _tickIntervalSeconds;
    private double _presentationTicks;
    private Label _speedBadge = null!;
    private PanelContainer _speedPanel = null!;
    private Button _menuButton = null!;
    private Label _matchClock = null!;
    private int _clockSeconds = -1;
    private HBoxContainer _orderButtons = null!;
    private Button _attackMoveButton = null!;
    private Button _stopButton = null!;
    public MatchSpeed Speed { get; private set; } = MatchSpeed.Normal;
    public int PresentationTick => (int)_presentationTicks;

    public void SetMatchSpeed(MatchSpeed speed, bool remember = true)
    {
        if (!Enum.IsDefined(speed)) return;
        Speed = speed;
        if (_speedPanel is not null) _speedPanel.Visible = Speed != MatchSpeed.Normal;
        if (_speedBadge is not null) _speedBadge.Text = $"SPEED  {MatchSpeedPreferences.Label(Speed)}";
        if (remember && !IsWatchingReplay) MatchSpeedPreferences.Save(Speed);
    }

    private void CreateSpeedBadge()
    {
        var layer = new CanvasLayer { Name = "MatchSpeedOverlay", Layer = 6 };
        AddChild(layer);
        _speedPanel = new PanelContainer { Name = "MatchSpeedPanel", MouseFilter = Control.MouseFilterEnum.Ignore,
            AnchorLeft = .5f, AnchorRight = .5f, OffsetLeft = -80, OffsetRight = 80, OffsetTop = 9, OffsetBottom = 38 };
        _speedPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#17232ce8"), BorderColor = new Color("#8aa3ac"),
            BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            ContentMarginLeft = 8, ContentMarginRight = 8, ContentMarginTop = 5, ContentMarginBottom = 5
        });
        _speedBadge = new Label { Name = "MatchSpeedLabel", HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore };
        _speedPanel.AddChild(_speedBadge);
        layer.AddChild(_speedPanel);

        // The clock stays next to the speed badge and reads simulated time, not
        // presentation time. Normal speed retains its existing hidden badge.
        var clockPanel = new PanelContainer
        {
            Name = "MatchClockPanel", MouseFilter = Control.MouseFilterEnum.Ignore,
            AnchorLeft = .5f, AnchorRight = .5f, OffsetLeft = 88, OffsetRight = 190,
            OffsetTop = 9, OffsetBottom = 38
        };
        clockPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#17232ce8"), BorderColor = new Color("#8aa3ac"),
            BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            ContentMarginLeft = 8, ContentMarginRight = 8, ContentMarginTop = 5, ContentMarginBottom = 5
        });
        _matchClock = new Label { Name = "MatchClock", HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore, Text = "00:00" };
        clockPanel.AddChild(_matchClock);
        layer.AddChild(clockPanel);

        // Independent playfield HUD, not inside the production sidebar. Center
        // on the playfield (excludes the 240px sidebar); room on either side
        // remains for Patrol and Guard without changing the production grid.
        _orderButtons = new HBoxContainer
        {
            Name = "UnitOrderButtons", AnchorLeft = .5f, AnchorRight = .5f, AnchorTop = 1, AnchorBottom = 1,
            OffsetLeft = -270, OffsetRight = 30, OffsetTop = -54, OffsetBottom = -10,
            Alignment = BoxContainer.AlignmentMode.Center, GrowHorizontal = Control.GrowDirection.Both,
            MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false
        };
        _orderButtons.AddThemeConstantOverride("separation", 6);
        _attackMoveButton = NewOrderButton("HudAttackMove", "Attack-move (A)", "Choose a destination; hold Shift on the ground click to queue.",
            Key.A, toggle: true);
        _stopButton = NewOrderButton("HudStop", "Stop (S)", "Stop selected units. Aircraft return to base.", Key.S, toggle: false);
        _orderButtons.AddChild(_attackMoveButton);
        _orderButtons.AddChild(_stopButton);
        layer.AddChild(_orderButtons);
        _menuButton = new Button
        {
            Name = "HudMenuButton",
            Text = "Menu (Esc)",
            TooltipText = "Pause match, open Settings, Controls, or Field Guide (Esc)",
            FocusMode = Control.FocusModeEnum.None,
            GrowHorizontal = Control.GrowDirection.Begin,
            GrowVertical = Control.GrowDirection.End,
            AnchorLeft = 1f,
            AnchorRight = 1f,
            OffsetLeft = -362,
            OffsetRight = -250,
            OffsetTop = 9,
            OffsetBottom = 38
        };
        _menuButton.AddThemeFontSizeOverride("font_size", 12);
        _menuButton.Pressed += OpenPauseMenu;
        layer.AddChild(_menuButton);
        SetMatchSpeed(MatchSpeedPreferences.Load(), remember: false);
        RefreshMatchHud(_snapshot.Match.Phase != MatchPhase.Ended &&
                        _snapshot.GetPlayer(LocalPlayerId)?.IsDefeated != true);
    }

    private Button NewOrderButton(string name, string text, string tooltip, Key key, bool toggle)
    {
        var button = new Button
        {
            Name = name, Text = text, TooltipText = tooltip, ToggleMode = toggle,
            FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = new Vector2(0, 44)
        };
        button.AddThemeFontSizeOverride("font_size", 14);
        button.Pressed += () => GetNode<BoxSelector>("BoxSelector").TryUseOrderAction(key);
        return button;
    }

    private void RefreshMatchHud(bool canPause)
    {
        if (_matchClock is null) return; // Replay has its own clock and controls.
        int seconds = _snapshot.CurrentTick / _rules.Sim.TickRateHz;
        if (seconds != _clockSeconds)
        {
            _clockSeconds = seconds;
            _matchClock.Text = $"{seconds / 60:D2}:{seconds % 60:D2}";
        }
        bool show = canPause && _selectedUnitIds.Count > 0;
        if (_orderButtons.Visible != show) _orderButtons.Visible = show;
        _attackMoveButton.SetPressedNoSignal(_cursorMode == CursorMode.AttackMove);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false, CtrlPressed: false, AltPressed: false, MetaPressed: false, ShiftPressed: false } key ||
            GetTree().Paused || _snapshot.Match.Phase == MatchPhase.Ended || IsReturningResult) return;
        int direction = key.Keycode switch { Key.Bracketleft => -1, Key.Bracketright => 1, _ => 0 };
        if (direction == 0) return;
        SetMatchSpeed((MatchSpeed)System.Math.Clamp((int)Speed + direction, 0, (int)MatchSpeed.Double));
        GetViewport().SetInputAsHandled();
    }

    private PackedScene _unitVisualScene = null!;
    private Node3D _buildingsLayer = null!;
    private Node3D _unitsLayer = null!;
    private Node3D _oreLayer = null!;
    private Node3D _bombsLayer = null!;
    private BattleEffects _effects = null!;
    public SkirmishAudio Audio { get; private set; } = null!;
    private readonly TutorialHints _tutorialHints = new();
    public bool HintsEnabled { get; private set; } = true;
    public TeamPalette Palette { get; private set; } = TeamPalette.Standard;

    public void SetTeamPalette(TeamPalette palette, bool remember = true)
    {
        if (!Enum.IsDefined(palette)) return;
        Palette = palette;
        bool contrast = Palette != TeamPalette.Standard;
        foreach (var building in _snapshot.Buildings)
        {
            if (!_buildingVisuals.TryGetValue(building.Id, out var visual)) continue;
            ModelLibrary.ApplyTeamColor(visual.Model, GetTeamColor(building.OwnerId));
            HealthBar.Update(visual.HpFill, visual.HpMaterial, building.MaxHp > 0 ? (float)building.Hp / building.MaxHp : 1f,
                building.Footprint.X * .85f, contrast);
        }
        foreach (var unit in _snapshot.Units)
        {
            if (_unitViews.TryGetValue(unit.Id, out var visual))
                visual.ApplyTeamPalette(unit, GetTeamColor(unit.OwnerId), contrast);
        }
        if (GetNodeOrNull("Sidebar")?.FindChild("Minimap", true, false) is Minimap minimap)
            minimap.SetPalette(palette);
        if (remember) TeamPalettePreferences.Save(palette);
    }

    public bool ReducedEffects => _effects.ReducedEffects;
    public void SetReducedEffects(bool enabled)
    {
        _effects.SetReducedEffects(enabled);
        EffectsPreferences.Save(enabled);
    }
    public string? CurrentHint { get; private set; }
    public string? HintBuildingCard => _tutorialHints.BuildingCardHint;
    public void SetHintsEnabled(bool enabled)
    {
        HintsEnabled = enabled;
        HintPreferences.Save(enabled);
        RefreshTutorialHint();
    }
    private void RefreshTutorialHint() =>
        CurrentHint = _tutorialHints.Observe(_snapshot, _selectedUnitIds, LocalPlayerId, HintsEnabled, _placingBuildingDefId);
    private FogOverlay _fog = null!;
    private MeshInstance3D _placementGhost = null!;
    private StandardMaterial3D _ghostMaterial = null!;
    private Node3D _rallyMarker = null!;
    private OrderVisuals _orderVisuals = null!;
    private StandardMaterial3D? _strikeMaterial;

    private readonly Dictionary<int, BuildingVisual> _buildingVisuals = new();
    private readonly Dictionary<int, UnitView> _unitViews = new();
    private readonly Dictionary<int, Node3D> _bombVisuals = new();
    private readonly List<Node3D> _strikeMarkers = new();
    private readonly Dictionary<Int2, Node3D> _oreVisuals = new();
    private readonly HashSet<int> _selectedUnitIds = new();

    private int? _selectedBuildingId;
    private CursorMode _cursorMode = CursorMode.Select;
    private string? _placingBuildingDefId;
    private Int2? _hoveredTile;
    private Vector3? _hoveredPoint;
    private Camera3D _camera = null!;

    public SimSnapshot CurrentSnapshot => _snapshot;
    public RulesDatabase Rules => _rules;
    public AttackAlertTracker AttackAlerts { get; private set; } = null!;
    public MatchStatsReport GetMatchResults() => _matchRecorder.GetReportForViewer(LocalPlayerId);
    public string? PlacingBuildingDefId => _placingBuildingDefId;
    public IReadOnlyCollection<int> SelectedUnitIds => _selectedUnitIds;
    public CursorMode CursorMode => _cursorMode;

    public IEnumerable<UnitSnapshot> SelectedUnits => _snapshot.Units.Where(u => _selectedUnitIds.Contains(u.Id));

    /// <summary>What a left-click at the mouse position would do. Null outside the playfield.</summary>
    public ClickIntent? HoveredClick { get; private set; }

    /// <summary>True while a selection box is being dragged.</summary>
    public bool IsBoxSelecting { get; set; }

    /// <summary>True when there is a selection and every unit in it flies.</summary>
    public bool IsOnlyAircraftSelected => _selectedUnitIds.Count > 0 && SelectedUnits.All(u => u.Aircraft is not null);

    public BuildingSnapshot? SelectedBuilding =>
        _selectedBuildingId is { } id ? _snapshot.Buildings.FirstOrDefault(b => b.Id == id) : null;

    public override void _Ready()
    {
        _camera = GetNode<Camera3D>("Camera3D");
        string data = SkirmishLaunch.DataDirectory();
        MatchChoice = SkirmishLaunch.Choice ?? new SkirmishChoice("proving_ground", "normal");
        _replay = SkirmishLaunch.TakeReplay();
        IsReturningResult = SkirmishLaunch.TakeReturningResult();
        MapDefinition map;
        MissionDefinition? mission;
        string difficulty;
        if (_replay is { } request)
        {
            var playback = request.Playback;
            _world = playback.World;
            _matchRecorder = playback.Stats;
            map = playback.Map;
            mission = playback.Mission;
            difficulty = playback.Difficulty;
            MatchSeed = playback.Seed;
            var visible = Enumerable.Repeat(VisibilityState.Visible, map.Width * map.Height).ToArray();
            _replayVisibility = new VisibilitySnapshot(map.Width, map.Height, visible);
        }
        else
        {
            _saveSession = SkirmishLaunch.TakeRestored() ?? MatchSaveSession.Create(data,
                MatchChoice.MapId, MatchChoice.Difficulty, MatchChoice.Seed ?? SkirmishLaunch.NewSeed(), MatchChoice.MissionId);
            _world = _saveSession.World;
            _matchRecorder = _saveSession.Stats;
            map = _saveSession.Map;
            mission = _saveSession.Mission;
            difficulty = _saveSession.Difficulty;
            MatchSeed = _saveSession.Seed;
            // The retained original result must not retire a file or record
            // mission progress a second time when returning from the viewer.
            _completedSlotHandled = IsReturningResult;
        }
        _rules = _world.Rules;
        _tickIntervalSeconds = 1.0 / _rules.Sim.TickRateHz;
        AttackAlerts = new AttackAlertTracker(_rules, LocalPlayerId);
        NextMission = null;
        if (mission is not null && !IsWatchingReplay)
        {
            var missions = SkirmishLaunch.LoadMissions(data, _rules, SkirmishLaunch.LoadMaps(data, _rules));
            int idx = Array.FindIndex(missions, m => m.Id == mission.Id);
            if (idx >= 0 && idx + 1 < missions.Length) NextMission = missions[idx + 1];
        }
        BuildTerrain(map);
        if (mission is not null)
        {
            GD.Print($"MISSION READY mission={mission.Id} map={map.Id} size={map.Width}x{map.Height} seed={MatchSeed}");
        }
        else
        {
            GD.Print($"SKIRMISH READY map={map.Id} difficulty={difficulty} size={map.Width}x{map.Height} seed={MatchSeed}");
        }
        _snapshot = ReadSnapshot();
        HintsEnabled = !IsWatchingReplay && HintPreferences.Load();
        RefreshTutorialHint();

        _unitVisualScene = GD.Load<PackedScene>("res://Scenes/UnitVisual.tscn");

        _buildingsLayer = new Node3D { Name = "BuildingsLayer" };
        _unitsLayer = new Node3D { Name = "UnitsLayer" };
        _oreLayer = new Node3D { Name = "OreLayer" };
        _bombsLayer = new Node3D { Name = "BombsLayer" };
        _effects = new BattleEffects { Name = "BattleEffects" };
        _fog = new FogOverlay(_world.Map.Width, _world.Map.Height);
        AddChild(_buildingsLayer);
        AddChild(_unitsLayer);
        AddChild(_oreLayer);
        AddChild(_bombsLayer);
        AddChild(_effects);
        Audio = new SkirmishAudio { Name = "SkirmishAudio" };
        AddChild(Audio);
        AddChild(_fog);
        _effects.Initialize(_camera, new Vector2(_world.Map.Width, _world.Map.Height));
        _effects.SetReducedEffects(EffectsPreferences.Load());
        SetTeamPalette(TeamPalettePreferences.Load(), remember: false);

        CreatePlacementGhost();
        CreateRallyMarker();
        _orderVisuals = new OrderVisuals { Name = "OrderVisuals" };
        AddChild(_orderVisuals);
        if (IsWatchingReplay)
        {
            // No playable sidebar, selector, pause/save or campaign result
            // overlay exists in the spectator presentation. Camera remains live.
            var sidebar = GetNode<CanvasLayer>("Sidebar");
            sidebar.Hide();
            sidebar.ProcessMode = ProcessModeEnum.Disabled;
            var selector = GetNode<BoxSelector>("BoxSelector");
            selector.Hide();
            selector.SetProcess(false);
            selector.SetProcessUnhandledInput(false);
            selector.ProcessMode = ProcessModeEnum.Disabled;
            SetMatchSpeed(MatchSpeed.Normal, remember: false);
            AddChild(new ReplayOverlay { Name = "ReplayOverlay" });
        }
        else
        {
            AddChild(new MissionGoalOverlay { Name = "MissionGoalOverlay" });
            AddChild(new MatchOverlay { Name = "MatchOverlay" });
            AddChild(new ConcessionOfferOverlay { Name = "ConcessionOfferOverlay" });
            CreateSpeedBadge();
            AddChild(new PauseOverlay { Name = "PauseOverlay" });
        }
        TextSizePreferences.ApplyTree(this);
        SyncVisuals(1f, 1f);

        if (GetNodeOrNull<OrthoCamera>("Camera3D") is { } cam)
        {
            var conyard = _snapshot.Buildings.FirstOrDefault(b => b.OwnerId == LocalPlayerId && b.DefId == "conyard");
            if (conyard is not null)
            {
                cam.FocusOnWorldPosition(new Vector3(conyard.OriginTile.X + conyard.Footprint.X / 2f,
                    0, conyard.OriginTile.Y + conyard.Footprint.Y / 2f));
            }
            else
            {
                var ownUnits = _snapshot.Units.Where(u => u.OwnerId == LocalPlayerId).ToArray();
                if (ownUnits.Length > 0)
                {
                    float avgX = ownUnits.Average(u => u.Pos.X / (float)_snapshot.MilliPerTile);
                    float avgZ = ownUnits.Average(u => u.Pos.Y / (float)_snapshot.MilliPerTile);
                    cam.FocusOnWorldPosition(new Vector3(avgX, 0, avgZ));
                }
            }
        }
    }

    private void BuildTerrain(MapDefinition map)
    {
        var ground = GetNode<MeshInstance3D>("Ground");
        // The scene template is shared. Do not reacquire its managed mesh wrapper
        // after a match was freed; allocate an independent plane for this match.
        var plane = new PlaneMesh { Size = new Vector2(map.Width, map.Height) };
        ground.Mesh = plane;
        ground.Position = new Vector3(map.Width / 2f, 0, map.Height / 2f);
        var layer = new Node3D { Name = "TerrainLayer" };
        AddChild(layer);
        var blocked = map.Blocked.SelectMany(r => r.Tiles()).ToHashSet();
        var opaque = map.Opaque.SelectMany(r => r.Tiles()).ToHashSet();
        blocked.UnionWith(opaque);
        foreach (var group in blocked.OrderBy(t => t.Y).ThenBy(t => t.X).GroupBy(opaque.Contains))
        {
            var tiles = group.ToArray();
            var material = new StandardMaterial3D
            {
                AlbedoColor = group.Key ? new Color("#82786a") : new Color("#505b60"),
                Roughness = .93f
            };
            var instances = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = TerrainRockMesh.Create(group.Key, material),
                InstanceCount = tiles.Length
            };
            for (int i = 0; i < tiles.Length; i++)
            {
                var tile = tiles[i];
                instances.SetInstanceTransform(i, TerrainRockMesh.InstanceTransform(tile.X, tile.Y));
            }
            layer.AddChild(new MultiMeshInstance3D { Multimesh = instances });
        }
    }

    private SimSnapshot ReadSnapshot()
    {
        // Only a completed-match replay is entitled to reveal every tile.
        // Existing renderer adapters use a local-view visibility contract; a
        // fully visible replay-only snapshot is never produced for live play.
        if (_replay is not null && _replayVisibility is { } visibility)
            return _world.CreateSnapshot() with { ViewerPlayerId = LocalPlayerId, Visibility = visibility };
        return _world.CreateSnapshotForPlayer(LocalPlayerId);
    }

    public override void _Process(double delta)
    {
        double multiplier = MatchSpeedPreferences.Multiplier(Speed);
        bool advancing = !IsReturningResult && (IsWatchingReplay
            ? !ReplayPaused && !ReplayFinished && !ReplayFailed
            : _snapshot.Match.Phase != MatchPhase.Ended);
        double matchDelta = advancing ? delta * multiplier : 0;
        if (advancing)
        {
            _presentationTicks += delta * Rules.Sim.TickRateHz;
            AttackAlerts.UpdatePresentationTick(PresentationTick);
            _accumulator += System.Math.Min(delta, 0.25) * multiplier;
        }
        else _accumulator = 0;

        while (_accumulator >= _tickIntervalSeconds)
        {
            _accumulator -= _tickIntervalSeconds;
            var previous = _snapshot;
            if (_replay is { } replay)
            {
                try { replay.Playback.Step(); }
                catch (ReplayValidationException error)
                {
                    ReplayFailed = true;
                    SetReplayPaused(true);
                    GD.PushWarning("Replay stopped: " + error.Message);
                    _accumulator = 0;
                    break;
                }
            }
            else _saveSession.Step();
            _snapshot = ReadSnapshot();
            if (!IsWatchingReplay && !_completedSlotHandled && _saveSession.RestoredSaveDigest is { } digest &&
                (_snapshot.Match.Phase == MatchPhase.Ended || _snapshot.GetPlayer(LocalPlayerId)?.IsDefeated == true))
            {
                _completedSlotHandled = true;
                MatchSaveSlot.MarkFinished(digest);
            }
            SkirmishSoundCues.Observe(previous, _snapshot, LocalPlayerId, sound => Audio.TryPlay(sound, PresentationTick));
            AttackAlerts.Observe(previous, _snapshot, PresentationTick);
            _effects.SetViewerSnapshot(_snapshot);
            PlayTickEvents();
            PruneDeadSelections();
            RefreshTutorialHint();
            // Do not keep stepping the finished original; its last hash and
            // statistics are the source of the independently watched result.
            if (_snapshot.Match.Phase == MatchPhase.Ended || ReplayFinished)
            {
                _accumulator = 0;
                break;
            }
        }
        RefreshTutorialHint();

        if (_menuButton is not null)
        {
            bool canPause = _snapshot.Match.Phase != MatchPhase.Ended &&
                            _snapshot.GetPlayer(LocalPlayerId)?.IsDefeated != true;
            if (_menuButton.Visible != canPause) _menuButton.Visible = canPause;
            RefreshMatchHud(canPause);
        }
        SyncVisuals(!advancing || _snapshot.Match.Phase == MatchPhase.Ended ? 1f :
            (float)(_accumulator / _tickIntervalSeconds), (float)matchDelta);
        UpdatePlacementGhost();
        UpdateRallyMarker();
        UpdateDefenseRange();
        _orderVisuals.SetQueuedOrders(_snapshot, _selectedUnitIds);
        _orderVisuals.Advance(delta, _snapshot);
        UpdateStrikeMarkers();
        _effects.Advance((float)matchDelta);
    }

    public bool ConcessionOffered => !IsWatchingReplay && !IsReturningResult && _saveSession.ConcessionOffered;
    public void DecideConcession(bool accept)
    {
        if (ConcessionOffered) _saveSession.DecideConcession(accept);
    }

    public void SaveMatch(string path)
    {
        if (IsWatchingReplay || IsReturningResult)
            throw new ReplayValidationException("A watched or completed match cannot overwrite the saved slot.");
        _saveSession.Save(path);
    }

    internal MatchSaveSession CompletedSessionForReplay()
    {
        if (IsWatchingReplay || _world.Match.Phase != MatchPhase.Ended)
            throw new ReplayValidationException("Only a completed live match can be watched.");
        return _saveSession;
    }

    public void SetReplayPaused(bool paused)
    {
        if (!IsWatchingReplay) return;
        ReplayPaused = paused;
        _accumulator = 0;
        Audio.SetPaused(paused);
    }

    public void ReturnFromReplay()
    {
        if (_leavingReplay || _replay is not { } replay) return;
        _leavingReplay = true;
        SkirmishLaunch.SelectCompletedResult(replay.Original, replay.Choice);
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
    }

    public void OpenPauseMenu()
    {
        if (IsWatchingReplay) { SetReplayPaused(!ReplayPaused); return; }
        GetNode<PauseOverlay>("PauseOverlay").Open();
    }

    public void SubmitCommand(ISimCommand command)
    {
        if (IsWatchingReplay || IsReturningResult || _snapshot.Match.Phase == MatchPhase.Ended) return;
        _world.EnqueueCommand(command);
        _orderVisuals.ObserveSubmission(command, _snapshot);
        // The acknowledgement says the local UI submitted an order, not that
        // a hidden target was hit or that the command succeeded.
        if (command.PlayerId == LocalPlayerId && command is (MoveUnitsCommand or AttackTargetCommand or
            AttackMoveCommand or AirStrikeCommand or StopCommand or SetRallyPointCommand or IQueuedGroundCommand))
            Audio.TryPlay(SkirmishSound.Order, PresentationTick);
    }

    public void BeginPlacementMode(string buildingDefId)
    {
        if (IsWatchingReplay || IsReturningResult || _snapshot.Match.Phase == MatchPhase.Ended) return;
        _placingBuildingDefId = buildingDefId;
        _cursorMode = CursorMode.Select;
    }

    public void SetCursorMode(CursorMode mode)
    {
        if (IsWatchingReplay || IsReturningResult || _snapshot.Match.Phase == MatchPhase.Ended) return;
        _cursorMode = mode;
        if (mode != CursorMode.Select)
        {
            CancelPlacementMode();
        }
    }

    public bool CanPlaceBuilding(string defId, Int2 originTile) =>
        _world.CanPlaceBuilding(LocalPlayerId, defId, originTile);

    public void CancelPlacementMode()
    {
        _placingBuildingDefId = null;
        _placementGhost.Visible = false;
    }

    /// <summary>Sets the ground point under the cursor, or null when it is off the playfield.</summary>
    public void UpdateHoveredTile(Vector3? groundPoint)
    {
        _hoveredPoint = groundPoint;
        _hoveredTile = groundPoint is { } p ? new Int2(Mathf.FloorToInt(p.X), Mathf.FloorToInt(p.Z)) : null;
        HoveredClick = groundPoint is { } point ? ResolveClick(point) : null;
    }

    public void SetSelectedUnits(IEnumerable<int> unitIds)
    {
        if (IsWatchingReplay || IsReturningResult || _snapshot.Match.Phase == MatchPhase.Ended) return;
        // Snapshot the request before replacing it: additive gestures may enumerate the current selection.
        var requested = unitIds.ToHashSet();
        _selectedBuildingId = null;
        _selectedUnitIds.Clear();
        foreach (var unit in _snapshot.Units)
        {
            if (IsLivingOwnUnit(unit) && requested.Contains(unit.Id)) _selectedUnitIds.Add(unit.Id);
        }
    }

    private static bool IsLivingOwnUnit(UnitSnapshot unit) => unit.OwnerId == LocalPlayerId && unit.Hp > 0;

    /// <summary>Explicit selection gestures can pick a living own unit, including an aircraft in flight.</summary>
    public bool TryPickOwnUnitForSelection(Vector3 worldPoint, out int unitId) =>
        TryPickUnit(worldPoint, IsLivingOwnUnit, isNearEnough: false, out unitId);

    public IEnumerable<int> FightingUnitIds() => _snapshot.Units.Where(u => IsLivingOwnUnit(u) &&
        u.HarvesterState is null && (_rules.GetUnit(u.DefId).IsArmed || _rules.GetUnit(u.DefId).Bomb is not null))
        .Select(u => u.Id);

    // One definition serves both the I shortcut and the sidebar count.
    private IEnumerable<UnitSnapshot> StandingIdleMiners() =>
        _snapshot.Units.Where(u => IsLivingOwnUnit(u) && u.HarvesterState == HarvesterFsmState.Idle && u.Pos == u.PrevPos);

    public int IdleMinerCount => StandingIdleMiners().Count();

    public UnitSnapshot? NextIdleMiner(int previousId)
    {
        var idle = StandingIdleMiners().OrderBy(u => u.Id).ToArray();
        return idle.FirstOrDefault(u => u.Id > previousId) ?? idle.FirstOrDefault();
    }

    public void SelectBuilding(int buildingId)
    {
        if (IsWatchingReplay || IsReturningResult || _snapshot.Match.Phase == MatchPhase.Ended) return;
        _selectedUnitIds.Clear();
        _selectedBuildingId = buildingId;
    }

    /// <summary>
    /// Finds the player's building drawn over a ground point, i.e. the one the player sees under the cursor.
    /// </summary>
    public bool TryPickOwnBuildingAtWorldPoint(Vector3 worldPoint, out int buildingId) =>
        TryPickVisibleBuilding(worldPoint, out buildingId, out int ownerId) && ownerId == LocalPlayerId;

    /// <summary>
    /// Decides what a left-click on a ground point does. The cursor, the hint line and the click itself all use this, so they
    /// always agree.
    /// </summary>
    public ClickIntent ResolveClick(Vector3 worldPoint)
    {
        int id;
        if (_selectedUnitIds.Count == 0)
        {
            bool setsRally = SelectedBuilding is { IsProducer: true } producer && !_rules.GetBuilding(producer.DefId).IsAirfield;
            // Nothing else competes for the click unless it can set a rally point, so it may miss a unit by a little.
            if (TryPickUnit(worldPoint, IsLivingOwnUnit, isNearEnough: !setsRally, out id))
            {
                return new ClickIntent(ClickAction.SelectUnit, worldPoint, id);
            }
            if (TryPickOwnBuildingAtWorldPoint(worldPoint, out id))
            {
                return new ClickIntent(ClickAction.SelectBuilding, worldPoint, id);
            }
            return new ClickIntent(setsRally ? ClickAction.SetRallyPoint : ClickAction.Deselect, worldPoint);
        }

        if (TryPickEnemyUnderCursor(worldPoint, out id))
        {
            return new ClickIntent(ClickAction.Attack, worldPoint, id);
        }

        // Own jets in the air do not count: one flying over the target must not block another strike on it.
        if (TryPickUnit(worldPoint, u => IsLivingOwnUnit(u) && u.AltitudeMilli == 0, isNearEnough: false, out id))
        {
            return new ClickIntent(ClickAction.SelectUnit, worldPoint, id);
        }
        if (TryPickOwnBuildingAtWorldPoint(worldPoint, out id))
        {
            return new ClickIntent(ClickAction.SelectBuilding, worldPoint, id);
        }
        if (TryPickEnemyNear(worldPoint, out id))
        {
            return new ClickIntent(ClickAction.Attack, worldPoint, id);
        }
        if (!IsOnlyAircraftSelected)
        {
            return new ClickIntent(ClickAction.Move, worldPoint);
        }

        // Bombs hurt their owner too. A slip of the mouse next to one's own base calls the jets home instead of flattening it.
        return new ClickIntent(IsOwnBuildingInBlastOf(worldPoint) ? ClickAction.ReturnToBase : ClickAction.Bomb, worldPoint);
    }

    /// <summary>
    /// Finds the enemy unit or building drawn over a ground point that the selection can hurt. The cursor has to be on the
    /// target, not just near it.
    /// </summary>
    public bool TryPickEnemyUnderCursor(Vector3 worldPoint, out int entityId)
    {
        if (TryPickUnit(worldPoint, IsEnemyUnitInReach, isNearEnough: false, out entityId)) return true;
        return TryPickVisibleBuilding(worldPoint, out entityId, out _) && IsEnemyBuildingInReach(entityId);
    }

    /// <summary>
    /// Finds an enemy close to a ground point: small moving units are hard to hit, and the flat parts of a building's plot are
    /// not part of its model.
    /// </summary>
    private bool TryPickEnemyNear(Vector3 worldPoint, out int entityId)
    {
        if (TryPickUnit(worldPoint, IsEnemyUnitInReach, isNearEnough: true, out entityId)) return true;
        entityId = _snapshot.Buildings.FirstOrDefault(b => ContainsWorldPoint(b, worldPoint) && IsEnemyBuildingInReach(b.Id))?.Id ?? 0;
        return entityId != 0;
    }

    private bool IsEnemyUnitInReach(UnitSnapshot unit) =>
        unit.OwnerId != LocalPlayerId &&
        CanSelectionHurt(unit.AltitudeMilli == 0 ? TargetLayers.Ground : TargetLayers.Air, _rules.GetUnit(unit.DefId).ArmorType);

    private bool IsEnemyBuildingInReach(int buildingId) =>
        _snapshot.Buildings.Any(b => b.Id == buildingId && b.OwnerId != LocalPlayerId &&
                                     CanSelectionHurt(TargetLayers.Ground, _rules.GetBuilding(b.DefId).ArmorType));

    /// <summary>
    /// The simulation ignores an attack order for units that cannot hurt the target. If that is all of them, the click has to
    /// mean what is below it.
    /// </summary>
    private bool CanSelectionHurt(TargetLayers layer, string armorType) =>
        SelectedUnits.Select(u => _rules.GetUnit(u.DefId)).Any(def =>
            def.CanHit(layer, armorType) ||
            (layer == TargetLayers.Ground && def.Bomb is { } bomb && bomb.Warhead.ComputeDamage(bomb.Damage, armorType) > 0));

    /// <summary>
    /// Finds the unit drawn closest to a ground point as the player sees it. The point has to be on the unit, or with
    /// <paramref name="isNearEnough"/> just close to it.
    /// </summary>
    private bool TryPickUnit(Vector3 worldPoint, Func<UnitSnapshot, bool> isWanted, bool isNearEnough, out int entityId)
    {
        entityId = 0;
        Vector3 viewDir = -_camera.GlobalBasis.Z;
        float tilesPerPx = _camera.Size / GetViewport().GetVisibleRect().Size.Y;
        float alpha = (float)(_accumulator / _tickIntervalSeconds);
        float bestDistSq = float.MaxValue;

        foreach (var u in _snapshot.Units)
        {
            if (!isWanted(u)) continue;

            float reach = Mathf.Max(
                (float)_rules.GetUnit(u.DefId).RadiusMilli / _snapshot.MilliPerTile + UnitPickSlack,
                MinDirectPickPx * tilesPerPx);
            if (isNearEnough)
            {
                reach = Mathf.Max(reach, Mathf.Max(NearPickTiles, MinNearPickPx * tilesPerPx));
            }
            Vector3 toUnit = InterpolatedUnitPos(u, alpha) + new Vector3(0f, 0.3f, 0f) - worldPoint;
            float dSq = (toUnit - viewDir * toUnit.Dot(viewDir)).LengthSquared();
            if (dSq <= reach * reach && dSq < bestDistSq)
            {
                bestDistSq = dSq;
                entityId = u.Id;
            }
        }

        return entityId != 0;
    }

    /// <summary>The tile jets bomb for a click on a ground point: the nearest one on the map.</summary>
    public Int2 ToStrikeTile(Vector3 worldPoint) => new(
        Mathf.Clamp(Mathf.FloorToInt(worldPoint.X), 0, _snapshot.MapWidth - 1),
        Mathf.Clamp(Mathf.FloorToInt(worldPoint.Z), 0, _snapshot.MapHeight - 1));

    private bool IsOwnBuildingInBlastOf(Vector3 worldPoint)
    {
        // The bombs fall in a line centered on the aim point, so the reach is half that line plus the blast of the last bomb.
        float reach = SelectedUnits
            .Select(u => _rules.GetUnit(u.DefId))
            .Select(def => def is { Bomb: { } bomb, Aircraft: { } aircraft }
                ? bomb.BlastRadiusMilli + (aircraft.MaxAmmo - 1) * bomb.ReleaseIntervalTicks * def.SpeedMilliPerTick / 2
                : 0)
            .DefaultIfEmpty(0)
            .Max() / (float)_snapshot.MilliPerTile;
        Int2 tile = ToStrikeTile(worldPoint);
        var aim = new Vector2(tile.X + 0.5f, tile.Y + 0.5f);
        return _snapshot.Buildings.Any(b =>
        {
            var origin = new Vector2(b.OriginTile.X, b.OriginTile.Y);
            Vector2 nearest = aim.Clamp(origin, origin + new Vector2(b.Footprint.X, b.Footprint.Y));
            return b.OwnerId == LocalPlayerId && aim.DistanceTo(nearest) <= reach;
        });
    }

    /// <summary>
    /// Casts along the view direction to a ground point and returns the first building model hit. The camera is tilted,
    /// so a roof covers ground behind its building; comparing the point with footprints would pick the wrong one.
    /// </summary>
    private bool TryPickVisibleBuilding(Vector3 worldPoint, out int buildingId, out int ownerId)
    {
        buildingId = 0;
        ownerId = 0;
        Vector3 from = worldPoint + _camera.GlobalBasis.Z * PickRayLength;
        float bestDistSq = float.MaxValue;

        foreach (var b in _snapshot.Buildings)
        {
            if (!_buildingVisuals.TryGetValue(b.Id, out var vis)) continue;

            foreach (var (part, shape) in vis.PickShapes)
            {
                Transform3D toWorld = part.GlobalTransform;
                Transform3D toLocal = toWorld.AffineInverse();
                var hit = shape.IntersectSegment(toLocal * from, toLocal * worldPoint);
                if (hit.Count == 0) continue;

                float dSq = from.DistanceSquaredTo(toWorld * hit["position"].AsVector3());
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    buildingId = b.Id;
                    ownerId = b.OwnerId;
                }
            }
        }

        return buildingId != 0;
    }

    private static bool ContainsWorldPoint(BuildingSnapshot b, Vector3 worldPoint) =>
        worldPoint.X >= b.OriginTile.X && worldPoint.X <= b.OriginTile.X + b.Footprint.X &&
        worldPoint.Z >= b.OriginTile.Y && worldPoint.Z <= b.OriginTile.Y + b.Footprint.Y;

    private Vector2 ScreenPosition(UnitSnapshot u, float alpha, Camera3D camera) =>
        camera.UnprojectPosition(InterpolatedUnitPos(u, alpha) + new Vector3(0f, 0.3f, 0f));

    /// <summary>The player's units in a screen rectangle, which may reach beyond the screen after panning.</summary>
    public List<int> GetPlayerUnitsInScreenRect(Rect2 screenRect, Camera3D camera, string? defId = null)
    {
        var result = new List<int>();
        float alpha = (float)(_accumulator / _tickIntervalSeconds);

        foreach (var u in _snapshot.Units)
        {
            if (!IsLivingOwnUnit(u) || (defId is not null && u.DefId != defId)) continue;
            if (screenRect.HasPoint(ScreenPosition(u, alpha, camera)))
            {
                result.Add(u.Id);
            }
        }

        return result;
    }

    private void PruneDeadSelections()
    {
        if (SelectedBuilding is null)
        {
            _selectedBuildingId = null;
        }

        var alive = new HashSet<int>();
        foreach (var u in _snapshot.Units)
        {
            if (IsLivingOwnUnit(u))
            {
                alive.Add(u.Id);
            }
        }
        _selectedUnitIds.IntersectWith(alive);

        if (_cursorMode == CursorMode.AttackMove && _selectedUnitIds.Count == 0)
        {
            _cursorMode = CursorMode.Select;
        }
    }

    private void SyncVisuals(float alpha, float delta)
    {
        _effects.SetViewerSnapshot(_snapshot);
        SyncBuildings(delta);
        SyncUnits(alpha, delta);
        SyncBombs(alpha);
        SyncOre();
        _fog.Advance(_snapshot.Visibility!, delta);
    }

    private void SyncBuildings(float delta)
    {
        // Mark what a Repair or Sell click would hit, since a sale cannot be undone.
        int? toolTargetId = _cursorMode is CursorMode.Repair or CursorMode.Sell && _hoveredPoint is { } point &&
                            TryPickOwnBuildingAtWorldPoint(point, out int hoveredId)
            ? hoveredId
            : null;

        var seen = new HashSet<int>();
        foreach (var b in _snapshot.Buildings)
        {
            seen.Add(b.Id);
            if (!_buildingVisuals.TryGetValue(b.Id, out var vis))
            {
                vis = CreateBuildingVisual(b);
                _buildingsLayer.AddChild(vis.Root);
                _buildingVisuals[b.Id] = vis;
            }

            float ratio = b.MaxHp > 0 ? (float)b.Hp / b.MaxHp : 1f;
            HealthBar.Update(vis.HpFill, vis.HpMaterial, ratio, b.Footprint.X * 0.85f, Palette != TeamPalette.Standard);
            // A building in fog may have changed since it was seen, so do not claim to know its health.
            vis.HpFill.Visible = vis.HpBackground.Visible = !b.IsRemembered;
            vis.SelectionPlate.Visible = b.Id == _selectedBuildingId || b.Id == toolTargetId;
            vis.SelectionMaterial.AlbedoColor = b.Id == toolTargetId ? ToolTargetColor : SelectionColor;
            vis.StatusLabel.Text = DescribeBuildingStatus(b);
            if (!b.IsRemembered)
            {
                AnimateBuilding(b, vis, ratio, delta);
            }
        }

        var toRemove = new List<int>();
        foreach (int id in _buildingVisuals.Keys)
        {
            if (!seen.Contains(id)) toRemove.Add(id);
        }
        foreach (int id in toRemove)
        {
            _buildingVisuals[id].Root.QueueFree();
            _buildingVisuals.Remove(id);
        }
    }

    private static string DescribeBuildingStatus(BuildingSnapshot b)
    {
        if (b.OwnerId != LocalPlayerId || b.IsRemembered) return string.Empty;
        // The snapshot's IsWeaponOnline is the actual TurretSystem decision, not a color or HP heuristic.
        // Preserve the existing offline sign even while an owner is repairing the defense.
        if (b.IsArmed && !b.IsWeaponOnline)
            return b.IsRepairing ? (b.IsRepairPausedNoCredits ? "NO POWER · REPAIR: NO $" : "NO POWER · REPAIRING") : "NO POWER";
        if (b.IsRepairing) return b.IsRepairPausedNoCredits ? "REPAIR: NO $" : "REPAIRING";
        return b.IsPrimary ? "PRIMARY" : string.Empty;
    }

    private void AnimateBuilding(BuildingSnapshot b, BuildingVisual vis, float hpRatio, float delta)
    {
        const float turretTurnSpeed = 9f;
        const float recoilDistance = 0.09f;

        if (vis.Turret is { } turret)
        {
            float yaw = Mathf.RotateToward(turret.Rotation.Y, UnitView.Yaw(b.AimHeading), turretTurnSpeed * delta);
            turret.Rotation = new Vector3(0f, yaw, 0f);
        }
        if (vis.Barrel is { } barrel)
        {
            vis.Recoil = Mathf.Max(0f, vis.Recoil - delta * 4f);
            barrel.Position = vis.BarrelRest + new Vector3(0f, 0f, -recoilDistance * vis.Recoil);
        }
        vis.Radar?.RotateY(delta * 1.4f);

        vis.SmokeTimer -= delta;
        if (hpRatio < 0.5f && vis.SmokeTimer <= 0f)
        {
            vis.SmokeTimer = 0.1f;
            float spread = Mathf.Min(b.Footprint.X, b.Footprint.Y) * 0.5f;
            _effects.DamageSmoke(vis.Root.Position + Vector3.Up * vis.Height * 0.6f, spread, burning: hpRatio < 0.25f);
        }
    }

    private void SyncUnits(float alpha, float delta)
    {
        var seen = new HashSet<int>();
        foreach (var u in _snapshot.Units)
        {
            seen.Add(u.Id);
            if (!_unitViews.TryGetValue(u.Id, out var view))
            {
                view = new UnitView(u, _rules.GetUnit(u.DefId), _unitVisualScene, GetTeamColor(u.OwnerId));
                _unitsLayer.AddChild(view.Root);
                _unitViews[u.Id] = view;
            }
            view.Update(u, _snapshot.MilliPerTile, alpha, delta, _selectedUnitIds.Contains(u.Id), _effects, Palette != TeamPalette.Standard);
        }

        foreach (int id in _unitViews.Keys.Where(id => !seen.Contains(id)).ToArray())
        {
            _unitViews[id].Root.QueueFree();
            _unitViews.Remove(id);
        }
    }

    private void SyncBombs(float alpha)
    {
        var seen = new HashSet<int>();
        foreach (var bomb in _snapshot.Bombs)
        {
            seen.Add(bomb.Id);
            if (!_bombVisuals.TryGetValue(bomb.Id, out var model))
            {
                model = ModelLibrary.Instantiate("bomb");
                model.Scale = Vector3.One * 1.5f; // true to scale, they are hard to see falling
                _bombsLayer.AddChild(model);
                _bombVisuals[bomb.Id] = model;
            }

            Vector3 prev = MilliToWorld(bomb.PrevPos, bomb.PrevAltitudeMilli);
            Vector3 current = MilliToWorld(bomb.Pos, bomb.AltitudeMilli);
            model.Position = prev.Lerp(current, alpha);
            Vector3 way = current - prev;
            if (way.LengthSquared() > 0.0001f)
            {
                model.Rotation = new Vector3(
                    -Mathf.Atan2(way.Y, new Vector2(way.X, way.Z).Length()), Mathf.Atan2(way.X, way.Z), 0f);
            }
        }

        foreach (int id in _bombVisuals.Keys.Where(id => !seen.Contains(id)).ToArray())
        {
            _bombVisuals[id].QueueFree();
            _bombVisuals.Remove(id);
        }
    }

    // --- What happened this tick -------------------------------------------

    private void PlayTickEvents()
    {
        foreach (var attack in _snapshot.RecentAttacks)
        {
            PlayAttack(attack);
        }
        foreach (var explosion in _snapshot.RecentExplosions)
        {
            _effects.BomberExplosion(MilliToWorld(explosion.Pos), (float)explosion.BlastRadiusMilli / _snapshot.MilliPerTile);
        }
        foreach (var loss in _snapshot.RecentDestructions)
        {
            if (loss.IsBuilding)
            {
                PlayBuildingLoss(loss);
            }
            else
            {
                PlayUnitLoss(loss);
            }
        }
    }

    private void PlayAttack(AttackEventSnapshot attack)
    {
        // Fog blanks out one end of an attack. A hidden victim leaves only the shot, a hidden shooter only the hit.
        IReadOnlyList<Vector3> muzzles = [MilliToWorld(attack.FromPos) + Vector3.Up * 0.5f];
        Vector3 forward = Vector3.Back;
        if (attack.IsFromHidden)
        {
            Vector3 hit = MilliToWorld(attack.ToPos, attack.ToAltitudeMilli) + Vector3.Up * 0.35f;
            _effects.SmallExplosion(hit, 0.35f);
            return;
        }

        if (_unitViews.TryGetValue(attack.AttackerId, out var shooter))
        {
            muzzles = shooter.Fire(_snapshot.Units.FirstOrDefault(u => u.Id == attack.AttackerId)?.AimHeading);
            forward = shooter.AimDirection;
        }
        else if (_buildingVisuals.TryGetValue(attack.AttackerId, out var building))
        {
            building.Recoil = 1f;
            if (building.Turret is { } gun && _snapshot.Buildings.FirstOrDefault(b => b.Id == attack.AttackerId) is { } state)
            {
                // Defenses fire the moment they pick a target, so the gun has to point there before the shot leaves it.
                gun.Rotation = new Vector3(0f, UnitView.Yaw(state.AimHeading), 0f);
            }
            if (building.Muzzles.Count > 0)
            {
                muzzles = building.Muzzles.Select(m => m.GlobalPosition).ToArray();
            }
            if (building.Turret is { } turret)
            {
                forward = turret.GlobalBasis.Z.Normalized();
            }
        }

        Func<Vector3> target = attack.IsToHidden ? () => muzzles[0] + forward * 3f : TrackTarget(attack);
        foreach (Vector3 muzzle in muzzles)
        {
            switch (attack.WarheadId)
            {
                case "small_arms":
                    _effects.FireBullets(muzzle, target());
                    break;
                case "rocket":
                    _effects.FireRocket(muzzle, target);
                    break;
                case "flak":
                    _effects.FireFlak(muzzle, target);
                    break;
                default:
                    _effects.FireShell(muzzle, target(), 1f);
                    break;
            }
        }
    }

    /// <summary>
    /// Follows whatever was hit, so rockets and flak burst at a fast jet instead of behind it. Shots are fired before anything
    /// moves in a tick, so the victim is the unit that started the tick where the shot went.
    /// </summary>
    private Func<Vector3> TrackTarget(AttackEventSnapshot attack)
    {
        Vector3 last = MilliToWorld(attack.ToPos, attack.ToAltitudeMilli) + Vector3.Up * 0.3f;
        int? targetId = _snapshot.Units
            .FirstOrDefault(u => u.OwnerId == attack.TargetOwnerId && u.PrevPos == attack.ToPos)?.Id;
        return () =>
        {
            if (targetId is { } id && _unitViews.TryGetValue(id, out var view))
            {
                last = view.Root.GlobalPosition + Vector3.Up * 0.3f;
            }
            return last;
        };
    }

    private void PlayUnitLoss(DestructionEventSnapshot loss)
    {
        Vector3 at = MilliToWorld(loss.Pos, loss.AltitudeMilli);
        bool isInfantry = _rules.GetUnit(loss.DefId).Category == UnitCategories.Infantry;
        float size = Mathf.Max(0.85f, _rules.GetUnit(loss.DefId).RadiusMilli / 380f);
        if (!_unitViews.Remove(loss.EntityId, out var view))
        {
            if (!isInfantry) _effects.VehicleExplosion(at, size);
            return;
        }

        if (isInfantry)
        {
            _effects.LeaveBody(view.Model);
        }
        else if (loss.AltitudeMilli > 0)
        {
            _effects.CrashJet(view.Model, view.MovePerTick * _rules.Sim.TickRateHz);
        }
        else
        {
            _effects.VehicleExplosion(at, size);
            _effects.LeaveVehicleWreck(view.Model, size);
        }
        view.Root.QueueFree();
    }

    private void PlayBuildingLoss(DestructionEventSnapshot loss)
    {
        var footprint = _rules.GetBuilding(loss.DefId).Footprint;
        _effects.BuildingExplosion(MilliToWorld(loss.Pos), new Vector2(footprint.X, footprint.Y));
        if (_buildingVisuals.Remove(loss.EntityId, out var visual))
        {
            _effects.CollapseBuilding(visual.Model, visual.Height);
            visual.Root.QueueFree();
        }
    }

    private void SyncOre()
    {
        var seen = new HashSet<Int2>();
        foreach (var ore in _snapshot.OreTiles)
        {
            seen.Add(ore.Tile);
            if (!_oreVisuals.TryGetValue(ore.Tile, out var mesh))
            {
                mesh = ModelLibrary.Instantiate("ore");
                mesh.Position = new Vector3(ore.Tile.X + 0.5f, 0f, ore.Tile.Y + 0.5f);
                // A fixed per-tile spin keeps the field from looking stamped out.
                mesh.Rotation = new Vector3(0f, (ore.Tile.X * 7 + ore.Tile.Y * 13) % 6, 0f);
                _oreLayer.AddChild(mesh);
                _oreVisuals[ore.Tile] = mesh;
            }

            float density = ore.MaxAmount > 0 ? Mathf.Clamp((float)ore.Amount / ore.MaxAmount, 0.15f, 1f) : 0.2f;
            mesh.Scale = new Vector3(0.8f + 0.4f * density, 0.35f + 0.75f * density, 0.8f + 0.4f * density);
        }

        var toRemove = new List<Int2>();
        foreach (var tile in _oreVisuals.Keys)
        {
            if (!seen.Contains(tile)) toRemove.Add(tile);
        }
        foreach (var tile in toRemove)
        {
            _oreVisuals[tile].QueueFree();
            _oreVisuals.Remove(tile);
        }
    }

    private BuildingVisual CreateBuildingVisual(BuildingSnapshot b)
    {
        var root = new Node3D
        {
            Position = new Vector3(
                b.OriginTile.X + b.Footprint.X * 0.5f,
                0f,
                b.OriginTile.Y + b.Footprint.Y * 0.5f)
        };

        Node3D model = ModelLibrary.Instantiate(b.DefId, GetTeamColor(b.OwnerId));
        root.AddChild(model);
        float height = ModelLibrary.Height(model);
        Node3D? barrel = ModelLibrary.Find(model, "Barrel");

        // Only the model is clickable; the plate, label and HP bar below are not.
        var pickShapes = ModelLibrary.Meshes(model)
            .Select(part => (part, part.Mesh.GenerateTriangleMesh()))
            .ToArray();

        var selectionMat = new StandardMaterial3D
        {
            AlbedoColor = SelectionColor,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
        };
        var selectionPlate = new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(b.Footprint.X + 0.2f, 0.04f, b.Footprint.Y + 0.2f) },
            MaterialOverride = selectionMat,
            Position = new Vector3(0f, 0.02f, 0f),
            Visible = false
        };
        root.AddChild(selectionPlate);

        var statusLabel = new Label3D
        {
            Name = "BuildingStatus",
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            NoDepthTest = true,
            FontSize = 48,
            OutlineSize = 14,
            PixelSize = 0.01f,
            Modulate = new Color(1f, 0.9f, 0.35f),
            Position = new Vector3(0f, height + 0.65f, 0f)
        };
        root.AddChild(statusLabel);

        var (hpBg, hpFill, hpMat) = CreateHpBarNodes(b.Footprint.X * 0.85f, height + 0.25f);
        var bars = new Node3D { RotationDegrees = new Vector3(0f, HealthBar.YawDegrees, 0f) };
        bars.AddChild(hpBg);
        bars.AddChild(hpFill);
        root.AddChild(bars);

        return new BuildingVisual
        {
            Root = root,
            Model = model,
            Height = height,
            HpBackground = hpBg,
            HpFill = hpFill,
            HpMaterial = hpMat,
            SelectionPlate = selectionPlate,
            SelectionMaterial = selectionMat,
            PickShapes = pickShapes,
            StatusLabel = statusLabel,
            Turret = ModelLibrary.Find(model, "Turret"),
            Barrel = barrel,
            BarrelRest = barrel?.Position ?? Vector3.Zero,
            Muzzles = ModelLibrary.FindAll(model, "Muzzle"),
            Radar = ModelLibrary.Find(model, "Radar")
        };
    }

    private static (MeshInstance3D Bg, MeshInstance3D Fill, StandardMaterial3D FillMat) CreateHpBarNodes(float width, float heightY)
    {
        var bg = new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(width, 0.08f, 0.08f) },
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = new Color(0.1f, 0.1f, 0.1f),
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3(0f, heightY, 0f)
        };

        var fillMat = HealthBar.CreateFillMaterial();
        var fill = new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(width, 0.1f, 0.1f) },
            MaterialOverride = fillMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3(0f, heightY + 0.01f, 0f)
        };

        return (bg, fill, fillMat);
    }

    private void CreatePlacementGhost()
    {
        _ghostMaterial = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.15f, 0.95f, 0.25f, 0.45f),
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
        };
        _placementGhost = new MeshInstance3D
        {
            Name = "PlacementGhost",
            Mesh = new BoxMesh { Size = new Vector3(1f, 0.35f, 1f) },
            MaterialOverride = _ghostMaterial,
            Visible = false
        };
        AddChild(_placementGhost);
    }

    private void UpdatePlacementGhost()
    {
        if (_placingBuildingDefId is null || _hoveredTile is not { } tile ||
            !_rules.TryGetBuilding(_placingBuildingDefId, out var def) || def is null)
        {
            _placementGhost.Visible = false;
            return;
        }

        _placementGhost.Visible = true;
        _placementGhost.Scale = new Vector3(def.Footprint.X, 1f, def.Footprint.Y);
        _placementGhost.Position = new Vector3(
            tile.X + def.Footprint.X * 0.5f,
            0.2f,
            tile.Y + def.Footprint.Y * 0.5f);

        bool valid = _world.CanPlaceBuilding(LocalPlayerId, _placingBuildingDefId, tile);
        _ghostMaterial.AlbedoColor = valid
            ? new Color(0.15f, 0.95f, 0.25f, 0.45f)
            : new Color(0.95f, 0.15f, 0.15f, 0.45f);
    }

    private void CreateRallyMarker()
    {
        var material = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.3f, 1f, 0.45f),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha // drawn after the fog, which would hide it
        };
        _rallyMarker = new Node3D { Name = "RallyMarker", Visible = false };
        _rallyMarker.AddChild(new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.04f, BottomRadius = 0.04f, Height = 1.2f },
            MaterialOverride = material,
            Position = new Vector3(0f, 0.6f, 0f)
        });
        _rallyMarker.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(0.5f, 0.3f, 0.04f) },
            MaterialOverride = material,
            Position = new Vector3(0.25f, 1.05f, 0f)
        });
        AddChild(_rallyMarker);
    }

    private void UpdateRallyMarker()
    {
        var building = SelectedBuilding;
        var rallyPoint = building is { OwnerId: LocalPlayerId, Hp: > 0 } &&
            _snapshot.Match.Phase != MatchPhase.Ended ? building.RallyPoint : null;
        _rallyMarker.Visible = rallyPoint is not null;
        _orderVisuals.SetRallyLine(null, null);
        if (rallyPoint is { } tile && building is not null)
        {
            _rallyMarker.Position = new Vector3(tile.X + 0.5f, 0f, tile.Y + 0.5f);
            // The flag already existed; connect only the selected own Barracks/War Factory.
            if (building.DefId is "barracks" or "war_factory")
            {
                var from = new Vector3(building.OriginTile.X + building.Footprint.X * .5f, 0,
                    building.OriginTile.Y + building.Footprint.Y * .5f);
                _orderVisuals.SetRallyLine(from, _rallyMarker.Position);
            }
        }
    }

    private void UpdateDefenseRange()
    {
        if (_snapshot.Match.Phase == MatchPhase.Ended)
        {
            _orderVisuals.SetDefenseRange(null, default, 0);
            return;
        }

        BuildingDef? def = null;
        Int2 origin = default;
        if (_placingBuildingDefId is { } placing)
        {
            if (_hoveredTile is { } tile && _rules.TryGetBuilding(placing, out def)) origin = tile;
            else def = null;
        }
        else if (SelectedBuilding is { OwnerId: LocalPlayerId, Hp: > 0, IsRemembered: false } building)
        {
            def = _rules.GetBuilding(building.DefId);
            origin = building.OriginTile;
        }
        if (def is not { Category: "defense", IsArmed: true })
        {
            _orderVisuals.SetDefenseRange(null, default, 0);
            return;
        }
        var center = new Vector3(origin.X + def.Footprint.X * .5f, 0, origin.Y + def.Footprint.Y * .5f);
        _orderVisuals.SetDefenseRange(center, def.Footprint, def.AttackRangeMilli / (float)_snapshot.MilliPerTile);
    }

    /// <summary>Marks where the selected jets are about to drop their bombs.</summary>
    private void UpdateStrikeMarkers()
    {
        MilliPos[] aims = SelectedUnits
            .Select(u => u.Aircraft?.StrikeAim)
            .OfType<MilliPos>()
            .Distinct()
            .ToArray();

        while (_strikeMarkers.Count < aims.Length)
        {
            _strikeMarkers.Add(CreateStrikeMarker());
        }
        for (int i = 0; i < _strikeMarkers.Count; i++)
        {
            _strikeMarkers[i].Visible = i < aims.Length;
            if (i >= aims.Length) continue;

            _strikeMarkers[i].Position = MilliToWorld(aims[i]) + Vector3.Up * 0.06f;
            _strikeMarkers[i].Rotation = new Vector3(0f, Time.GetTicksMsec() * 0.0012f, 0f);
        }
    }

    private Node3D CreateStrikeMarker()
    {
        _strikeMaterial ??= new StandardMaterial3D
        {
            AlbedoColor = new Color(1f, 0.22f, 0.12f),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            NoDepthTest = true
        };
        var marker = new Node3D { Name = "StrikeMarker" };
        marker.AddChild(new MeshInstance3D
        {
            Mesh = new TorusMesh { InnerRadius = 0.72f, OuterRadius = 0.82f, Rings = 32, RingSegments = 4 },
            MaterialOverride = _strikeMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        for (int i = 0; i < 4; i++)
        {
            float angle = i * Mathf.Pi / 2f;
            marker.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(0.09f, 0.03f, 0.5f) },
                MaterialOverride = _strikeMaterial,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Position = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * 0.72f,
                Rotation = new Vector3(0f, angle, 0f)
            });
        }
        AddChild(marker);
        return marker;
    }

    private Vector3 InterpolatedUnitPos(UnitSnapshot u, float alpha)
    {
        Vector3 prev = MilliToWorld(u.PrevPos, u.PrevAltitudeMilli);
        Vector3 curr = MilliToWorld(u.Pos, u.AltitudeMilli);
        return prev.Lerp(curr, Mathf.Clamp(alpha, 0f, 1f));
    }

    private Vector3 MilliToWorld(MilliPos pos, int altitudeMilli = 0) =>
        new Vector3(pos.X, altitudeMilli, pos.Y) / _snapshot.MilliPerTile;

    private Color GetTeamColor(int ownerId) => TeamPalettePreferences.ModelColor(Palette, ownerId == LocalPlayerId);
}
