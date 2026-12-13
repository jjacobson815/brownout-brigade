using Godot;
using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;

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

/// <summary>
/// Thin Godot view/input adapter that drives SimWorld at a fixed 20 Hz tick,
/// interpolates unit transforms, and renders graybox 3D visuals from SimSnapshot.
/// </summary>
public partial class SimDriver : Node3D
{
    public const int LocalPlayerId = 1;

    // Long enough to start above every building; only the part above the ground matters.
    private const float PickRayLength = 50f;
    private const float UnitPickSlack = 0.15f;

    private static readonly Color SelectionColor = new(0.2f, 1f, 0.3f);
    private static readonly Color ToolTargetColor = new(1f, 0.55f, 0.1f);

    private sealed class BuildingVisual
    {
        public required Node3D Root { get; init; }
        public required MeshInstance3D HpFill { get; init; }
        public required StandardMaterial3D HpMaterial { get; init; }
        public required MeshInstance3D SelectionPlate { get; init; }
        public required StandardMaterial3D SelectionMaterial { get; init; }
        public required Label3D StatusLabel { get; init; }

        /// <summary>The solid parts of the model with their collision shapes, for mouse picking.</summary>
        public required IReadOnlyList<(MeshInstance3D Part, TriangleMesh Shape)> PickShapes { get; init; }
        public Node3D? TurretPivot { get; init; }
    }

    private sealed class UnitVisual
    {
        public required Node3D Root { get; init; }
        public required MeshInstance3D BodyMesh { get; init; }
        public required MeshInstance3D TurretMesh { get; init; }
        public required MeshInstance3D SelectionRing { get; init; }
        public required MeshInstance3D HpFill { get; init; }
        public required StandardMaterial3D HpMaterial { get; init; }
        public required string DefId { get; init; }
    }

    private sealed class TracerVisual
    {
        public required MeshInstance3D Mesh { get; init; }
        public double RemainingSeconds { get; set; }
    }

    private RulesDatabase _rules = null!;
    private SimWorld _world = null!;
    private SimSnapshot _snapshot = null!;
    private double _accumulator;
    private double _tickIntervalSeconds;

    private PackedScene? _unitVisualScene;
    private Node3D _buildingsLayer = null!;
    private Node3D _unitsLayer = null!;
    private Node3D _oreLayer = null!;
    private Node3D _fxLayer = null!;
    private MeshInstance3D _placementGhost = null!;
    private StandardMaterial3D _ghostMaterial = null!;
    private Node3D _rallyMarker = null!;

    private readonly Dictionary<int, BuildingVisual> _buildingVisuals = new();
    private readonly Dictionary<int, UnitVisual> _unitVisuals = new();
    private readonly Dictionary<Int2, MeshInstance3D> _oreVisuals = new();
    private readonly List<TracerVisual> _tracers = new();
    private readonly HashSet<int> _selectedUnitIds = new();

    private int? _selectedBuildingId;
    private CursorMode _cursorMode = CursorMode.Select;
    private string? _placingBuildingDefId;
    private Int2? _hoveredTile;
    private Vector3? _hoveredPoint;
    private Camera3D _camera = null!;

    public SimSnapshot CurrentSnapshot => _snapshot;
    public RulesDatabase Rules => _rules;
    public string? PlacingBuildingDefId => _placingBuildingDefId;
    public IReadOnlyCollection<int> SelectedUnitIds => _selectedUnitIds;
    public CursorMode CursorMode => _cursorMode;

    public BuildingSnapshot? SelectedBuilding =>
        _selectedBuildingId is { } id ? _snapshot.Buildings.FirstOrDefault(b => b.Id == id) : null;

    public override void _Ready()
    {
        _camera = GetNode<Camera3D>("Camera3D");
        string rulesPath = ResolveRulesPath();
        _rules = RulesDatabase.LoadFromFile(rulesPath);
        _tickIntervalSeconds = 1.0 / _rules.Sim.TickRateHz;

        _world = new SimWorld(_rules, seed: 2026, mapWidth: 64, mapHeight: 64, 1, 2);
        InitializeSkirmishMap();
        _snapshot = _world.CreateSnapshot();

        _unitVisualScene = ResourceLoader.Load<PackedScene>("res://Scenes/UnitVisual.tscn");

        _buildingsLayer = new Node3D { Name = "BuildingsLayer" };
        _unitsLayer = new Node3D { Name = "UnitsLayer" };
        _oreLayer = new Node3D { Name = "OreLayer" };
        _fxLayer = new Node3D { Name = "FxLayer" };
        AddChild(_buildingsLayer);
        AddChild(_unitsLayer);
        AddChild(_oreLayer);
        AddChild(_fxLayer);

        CreatePlacementGhost();
        CreateRallyMarker();
        AddChild(new MatchOverlay { Name = "MatchOverlay" });
        SyncStaticAndUnitVisuals(1.0f);

        if (GetNodeOrNull<OrthoCamera>("Camera3D") is { } cam)
        {
            cam.FocusOnWorldPosition(new Vector3(9.5f, 0f, 9.5f));
        }
    }

    private static string ResolveRulesPath()
    {
        string direct = ProjectSettings.GlobalizePath("res://../../data/rules.json");
        if (File.Exists(direct))
        {
            return direct;
        }

        string current = ProjectSettings.GlobalizePath("res://");
        for (int i = 0; i < 6; i++)
        {
            string candidate = Path.Combine(current, "data", "rules.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }
            string? parent = Directory.GetParent(current)?.FullName;
            if (parent is null) break;
            current = parent;
        }

        throw new FileNotFoundException("Could not locate data/rules.json from Godot project path.");
    }

    private void InitializeSkirmishMap()
    {
        // Player 1 base: ConYard + nearby 4x4 ore patch
        _world.SpawnBuildingDirect(1, "conyard", new Int2(8, 8));
        for (int y = 8; y <= 11; y++)
        {
            for (int x = 15; x <= 18; x++)
            {
                _world.Map.SetOre(new Int2(x, y), _rules.Ore.MaxAmountPerTile);
            }
        }

        // Player 2 idle dummy base + 2 enemy Light Tanks across the map
        _world.SpawnBuildingDirect(2, "conyard", new Int2(48, 48));
        _world.SpawnBuildingDirect(2, "power_plant", new Int2(45, 48));
        _world.SpawnUnitDirect(2, "light_tank", new Int2(42, 46));
        _world.SpawnUnitDirect(2, "light_tank", new Int2(42, 49));
    }

    public override void _Process(double delta)
    {
        _accumulator += System.Math.Min(delta, 0.25);

        bool stepped = false;
        while (_accumulator >= _tickIntervalSeconds)
        {
            _accumulator -= _tickIntervalSeconds;
            _world.Step();
            stepped = true;
        }

        if (stepped)
        {
            _snapshot = _world.CreateSnapshot();
            SpawnAttackTracers(_snapshot);
            PruneDeadSelections();
        }

        float alpha = (float)(_accumulator / _tickIntervalSeconds);
        SyncStaticAndUnitVisuals(alpha);
        UpdateTracers(delta);
        UpdatePlacementGhost();
        UpdateRallyMarker();
    }

    public void SubmitCommand(ISimCommand command)
    {
        _world.EnqueueCommand(command);
    }

    public void BeginPlacementMode(string buildingDefId)
    {
        _placingBuildingDefId = buildingDefId;
        _cursorMode = CursorMode.Select;
    }

    public void SetCursorMode(CursorMode mode)
    {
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
    }

    public void SetSelectedUnits(IEnumerable<int> unitIds)
    {
        _selectedBuildingId = null;
        _selectedUnitIds.Clear();
        foreach (int id in unitIds)
        {
            _selectedUnitIds.Add(id);
        }
    }

    public void SelectBuilding(int buildingId)
    {
        _selectedUnitIds.Clear();
        _selectedBuildingId = buildingId;
    }

    /// <summary>
    /// Finds the player's building drawn over a ground point, i.e. the one the player sees under the cursor.
    /// </summary>
    public bool TryPickOwnBuildingAtWorldPoint(Vector3 worldPoint, out int buildingId) =>
        TryPickVisibleBuilding(worldPoint, out buildingId, out int ownerId) && ownerId == LocalPlayerId;

    /// <summary>
    /// Finds the enemy unit or building drawn over a ground point. Unlike <see cref="TryPickEnemyEntityAtWorldPoint"/>,
    /// the cursor has to be on the target, not just near it.
    /// </summary>
    public bool TryPickEnemyUnderCursor(Vector3 worldPoint, out int entityId)
    {
        entityId = 0;
        Vector3 viewDir = -_camera.GlobalBasis.Z;
        float alpha = (float)(_accumulator / _tickIntervalSeconds);
        float bestDistSq = float.MaxValue;

        foreach (var u in _snapshot.Units)
        {
            if (u.OwnerId == LocalPlayerId) continue;

            float radius = (float)_rules.GetUnit(u.DefId).RadiusMilli / _snapshot.MilliPerTile + UnitPickSlack;
            Vector3 toUnit = InterpolatedUnitPos(u, alpha) + new Vector3(0f, 0.3f, 0f) - worldPoint;
            float dSq = (toUnit - viewDir * toUnit.Dot(viewDir)).LengthSquared();
            if (dSq <= radius * radius && dSq < bestDistSq)
            {
                bestDistSq = dSq;
                entityId = u.Id;
            }
        }

        return entityId != 0 ||
               (TryPickVisibleBuilding(worldPoint, out entityId, out int ownerId) && ownerId != LocalPlayerId);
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

    public bool TryPickEnemyEntityAtWorldPoint(Vector3 worldPoint, out int entityId)
    {
        entityId = 0;
        float bestDistSq = 1.6f * 1.6f;

        foreach (var u in _snapshot.Units)
        {
            if (u.OwnerId == LocalPlayerId) continue;
            Vector3 pos = MilliToWorld(u.Pos, _snapshot.MilliPerTile);
            float dx = pos.X - worldPoint.X;
            float dz = pos.Z - worldPoint.Z;
            float dSq = dx * dx + dz * dz;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                entityId = u.Id;
            }
        }

        if (entityId != 0)
        {
            return true;
        }

        foreach (var b in _snapshot.Buildings)
        {
            if (b.OwnerId == LocalPlayerId) continue;
            if (ContainsWorldPoint(b, worldPoint))
            {
                entityId = b.Id;
                return true;
            }
        }

        return false;
    }

    public List<int> GetPlayerUnitsInScreenRect(Rect2 screenRect, Camera3D camera)
    {
        var result = new List<int>();
        float alpha = (float)(_accumulator / _tickIntervalSeconds);

        foreach (var u in _snapshot.Units)
        {
            if (u.OwnerId != LocalPlayerId) continue;
            Vector3 worldPos = InterpolatedUnitPos(u, alpha);
            if (camera.IsPositionBehind(worldPos)) continue;
            Vector2 screenPos = camera.UnprojectPosition(worldPos + new Vector3(0f, 0.3f, 0f));
            if (screenRect.HasPoint(screenPos))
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
            if (u.OwnerId == LocalPlayerId)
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

    private void SyncStaticAndUnitVisuals(float alpha)
    {
        SyncBuildings();
        SyncUnits(alpha);
        SyncOre();
    }

    private void SyncBuildings()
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
            UpdateHpBar(vis.HpFill, vis.HpMaterial, ratio, b.Footprint.X * 0.85f);
            vis.SelectionPlate.Visible = b.Id == _selectedBuildingId || b.Id == toolTargetId;
            vis.SelectionMaterial.AlbedoColor = b.Id == toolTargetId ? ToolTargetColor : SelectionColor;
            vis.StatusLabel.Text = DescribeBuildingStatus(b);
            AimTurret(b, vis.TurretPivot);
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
        if (b.IsRepairing) return b.IsRepairPausedNoCredits ? "REPAIR: NO $" : "REPAIRING";
        if (b.IsArmed && !b.IsWeaponOnline) return "NO POWER";
        return b.IsPrimary ? "PRIMARY" : string.Empty;
    }

    private void AimTurret(BuildingSnapshot b, Node3D? pivot)
    {
        if (pivot is null || b.TargetEntityId is not { } targetId) return;

        var target = _snapshot.Units.FirstOrDefault(u => u.Id == targetId);
        if (target is null) return;

        Vector3 toTarget = MilliToWorld(target.Pos, _snapshot.MilliPerTile) - pivot.GlobalPosition;
        pivot.Rotation = new Vector3(0f, Mathf.Atan2(toTarget.X, toTarget.Z), 0f);
    }

    private void SyncUnits(float alpha)
    {
        var seen = new HashSet<int>();
        foreach (var u in _snapshot.Units)
        {
            seen.Add(u.Id);
            if (!_unitVisuals.TryGetValue(u.Id, out var vis))
            {
                vis = CreateUnitVisual(u);
                _unitsLayer.AddChild(vis.Root);
                _unitVisuals[u.Id] = vis;
            }

            Vector3 pos = InterpolatedUnitPos(u, alpha);
            Vector3 prev = MilliToWorld(u.PrevPos, _snapshot.MilliPerTile);
            Vector3 curr = MilliToWorld(u.Pos, _snapshot.MilliPerTile);
            Vector3 delta = curr - prev;
            if (delta.LengthSquared() > 0.0001f)
            {
                vis.BodyMesh.Rotation = new Vector3(0f, Mathf.Atan2(delta.X, delta.Z), 0f);
                vis.TurretMesh.Rotation = vis.BodyMesh.Rotation;
            }

            vis.Root.Position = pos;
            vis.SelectionRing.Visible = _selectedUnitIds.Contains(u.Id);

            if (u.DefId == "harvester" && u.CarryCapacity > 0)
            {
                float fill = (float)u.Cargo / u.CarryCapacity;
                vis.TurretMesh.Scale = new Vector3(1f, 0.25f + fill * 0.95f, 1f);
            }

            float hpRatio = u.MaxHp > 0 ? (float)u.Hp / u.MaxHp : 1f;
            UpdateHpBar(vis.HpFill, vis.HpMaterial, hpRatio, 0.85f);
        }

        var toRemove = new List<int>();
        foreach (int id in _unitVisuals.Keys)
        {
            if (!seen.Contains(id)) toRemove.Add(id);
        }
        foreach (int id in toRemove)
        {
            _unitVisuals[id].Root.QueueFree();
            _unitVisuals.Remove(id);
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
                mesh = new MeshInstance3D
                {
                    Mesh = new BoxMesh { Size = new Vector3(0.75f, 0.35f, 0.75f) },
                    MaterialOverride = new StandardMaterial3D
                    {
                        AlbedoColor = new Color(0.95f, 0.78f, 0.14f)
                    },
                    Position = new Vector3(ore.Tile.X + 0.5f, 0.175f, ore.Tile.Y + 0.5f)
                };
                _oreLayer.AddChild(mesh);
                _oreVisuals[ore.Tile] = mesh;
            }

            float density = ore.MaxAmount > 0 ? Mathf.Clamp((float)ore.Amount / ore.MaxAmount, 0.15f, 1f) : 0.2f;
            mesh.Scale = new Vector3(0.55f + 0.45f * density, 0.25f + 0.95f * density, 0.55f + 0.45f * density);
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

        Color teamColor = GetTeamColor(b.OwnerId);
        var baseMat = new StandardMaterial3D { AlbedoColor = teamColor };
        var accentMat = new StandardMaterial3D { AlbedoColor = teamColor.Lightened(0.25f) };

        float w = b.Footprint.X * 0.9f;
        float d = b.Footprint.Y * 0.9f;
        float baseH = b.DefId switch
        {
            "conyard" => 0.95f,
            "power_plant" => 0.75f,
            "refinery" => 0.85f,
            "war_factory" => 1.0f,
            "barracks" => 0.7f,
            "pillbox" => 0.45f,
            "gun_turret" => 0.5f,
            _ => 0.8f
        };

        var mainMesh = new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(w, baseH, d) },
            MaterialOverride = baseMat,
            Position = new Vector3(0f, baseH * 0.5f, 0f)
        };
        root.AddChild(mainMesh);

        if (b.DefId == "conyard")
        {
            var crane = new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(w * 0.45f, 0.7f, d * 0.45f) },
                MaterialOverride = accentMat,
                Position = new Vector3(-w * 0.15f, baseH + 0.35f, -d * 0.15f)
            };
            root.AddChild(crane);
        }
        else if (b.DefId == "power_plant")
        {
            for (int i = -1; i <= 1; i += 2)
            {
                var stack = new MeshInstance3D
                {
                    Mesh = new CylinderMesh { TopRadius = 0.25f, BottomRadius = 0.35f, Height = 0.9f },
                    MaterialOverride = accentMat,
                    Position = new Vector3(i * 0.42f, baseH + 0.45f, 0f)
                };
                root.AddChild(stack);
            }
        }
        else if (b.DefId == "refinery")
        {
            var silo = new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.45f, BottomRadius = 0.5f, Height = 1.1f },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.85f, 0.7f, 0.2f) },
                Position = new Vector3(w * 0.25f, baseH * 0.5f + 0.3f, 0f)
            };
            root.AddChild(silo);
        }
        else if (b.DefId == "war_factory")
        {
            var roof = new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(w * 0.85f, 0.45f, d * 0.6f) },
                MaterialOverride = accentMat,
                Position = new Vector3(0f, baseH + 0.22f, -d * 0.1f)
            };
            root.AddChild(roof);
        }

        else if (b.DefId == "barracks")
        {
            var roof = new MeshInstance3D
            {
                Mesh = new PrismMesh { Size = new Vector3(w, 0.55f, d) },
                MaterialOverride = accentMat,
                Position = new Vector3(0f, baseH + 0.275f, 0f)
            };
            root.AddChild(roof);
        }

        Node3D? turretPivot = null;
        if (b.IsArmed)
        {
            turretPivot = CreateTurretPivot(b.DefId, baseH, accentMat);
            root.AddChild(turretPivot);
        }

        // Everything added so far is the model itself; the plate, label and HP bar below are not clickable.
        var pickShapes = root.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false)
            .Cast<MeshInstance3D>()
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
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            NoDepthTest = true,
            FontSize = 48,
            OutlineSize = 14,
            PixelSize = 0.01f,
            Modulate = new Color(1f, 0.9f, 0.35f),
            Position = new Vector3(0f, baseH + 1.4f, 0f)
        };
        root.AddChild(statusLabel);

        var (hpBg, hpFill, hpMat) = CreateHpBarNodes(b.Footprint.X * 0.85f, baseH + 0.9f);
        root.AddChild(hpBg);
        root.AddChild(hpFill);

        return new BuildingVisual
        {
            Root = root,
            HpFill = hpFill,
            HpMaterial = hpMat,
            SelectionPlate = selectionPlate,
            SelectionMaterial = selectionMat,
            PickShapes = pickShapes,
            StatusLabel = statusLabel,
            TurretPivot = turretPivot
        };
    }

    /// <summary>Rotating gun whose barrel points along +Z at zero rotation.</summary>
    private static Node3D CreateTurretPivot(string defId, float baseHeight, Material headMaterial)
    {
        bool isLight = defId == "pillbox";
        float barrelLength = isLight ? 0.45f : 0.85f;
        float barrelWidth = isLight ? 0.08f : 0.14f;

        var pivot = new Node3D { Position = new Vector3(0f, baseHeight + 0.14f, 0f) };
        pivot.AddChild(new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.24f, BottomRadius = 0.32f, Height = 0.28f },
            MaterialOverride = headMaterial
        });
        pivot.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(barrelWidth, barrelWidth, barrelLength) },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.16f, 0.17f, 0.2f) },
            Position = new Vector3(0f, 0.02f, 0.2f + barrelLength * 0.5f)
        });
        return pivot;
    }

    private UnitVisual CreateUnitVisual(UnitSnapshot u)
    {
        Node3D root;
        MeshInstance3D bodyMesh;
        MeshInstance3D turretMesh;
        MeshInstance3D selectionRing;
        MeshInstance3D hpFill;

        if (_unitVisualScene is not null)
        {
            root = _unitVisualScene.Instantiate<Node3D>();
            bodyMesh = root.GetNode<MeshInstance3D>("BodyMesh");
            turretMesh = root.GetNode<MeshInstance3D>("TurretMesh");
            selectionRing = root.GetNode<MeshInstance3D>("SelectionRing");
            hpFill = root.GetNode<MeshInstance3D>("HpFill");
        }
        else
        {
            root = new Node3D();
            bodyMesh = new MeshInstance3D { Name = "BodyMesh" };
            turretMesh = new MeshInstance3D { Name = "TurretMesh" };
            selectionRing = new MeshInstance3D { Name = "SelectionRing" };
            var (bg, fill, _) = CreateHpBarNodes(0.85f, 1.0f);
            hpFill = fill;
            root.AddChild(bodyMesh);
            root.AddChild(turretMesh);
            root.AddChild(selectionRing);
            root.AddChild(bg);
            root.AddChild(hpFill);
        }

        Color teamColor = GetTeamColor(u.OwnerId);
        if (u.DefId == "harvester")
        {
            bodyMesh.Mesh = new BoxMesh { Size = new Vector3(0.72f, 0.42f, 0.92f) };
            bodyMesh.Position = new Vector3(0f, 0.21f, 0f);
            bodyMesh.MaterialOverride = new StandardMaterial3D { AlbedoColor = teamColor.Lerp(new Color(0.95f, 0.65f, 0.15f), 0.45f) };

            turretMesh.Mesh = new BoxMesh { Size = new Vector3(0.54f, 0.36f, 0.54f) };
            turretMesh.Position = new Vector3(0f, 0.55f, -0.1f);
            turretMesh.MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.92f, 0.78f, 0.16f) };
        }
        else if (_rules.GetUnit(u.DefId).Category == UnitCategories.Infantry)
        {
            bodyMesh.Mesh = new CapsuleMesh { Radius = 0.14f, Height = 0.55f };
            bodyMesh.Position = new Vector3(0f, 0.28f, 0f);
            bodyMesh.MaterialOverride = new StandardMaterial3D { AlbedoColor = teamColor };

            // The "turret" is the carried weapon: a slim rifle, or a bulky shoulder launcher.
            bool isRocket = u.DefId == "rocket_infantry";
            turretMesh.Mesh = new BoxMesh
            {
                Size = isRocket ? new Vector3(0.14f, 0.14f, 0.6f) : new Vector3(0.05f, 0.05f, 0.42f)
            };
            turretMesh.Position = new Vector3(0f, isRocket ? 0.56f : 0.36f, 0f);
            turretMesh.MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = isRocket ? new Color(0.85f, 0.75f, 0.3f) : new Color(0.14f, 0.14f, 0.16f)
            };
            selectionRing.Scale = new Vector3(0.55f, 1f, 0.55f);
        }
        else if (u.DefId == "heavy_tank")
        {
            bodyMesh.Mesh = new BoxMesh { Size = new Vector3(0.76f, 0.36f, 0.96f) };
            bodyMesh.Position = new Vector3(0f, 0.18f, 0f);
            bodyMesh.MaterialOverride = new StandardMaterial3D { AlbedoColor = teamColor.Darkened(0.18f) };

            turretMesh.Mesh = new BoxMesh { Size = new Vector3(0.48f, 0.28f, 0.56f) };
            turretMesh.Position = new Vector3(0f, 0.48f, -0.04f);
            turretMesh.MaterialOverride = new StandardMaterial3D { AlbedoColor = teamColor.Lightened(0.12f) };
            turretMesh.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(0.12f, 0.12f, 0.65f) },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.16f, 0.17f, 0.2f) },
                Position = new Vector3(0f, 0.02f, 0.45f)
            });
            selectionRing.Scale = new Vector3(1.15f, 1f, 1.15f);
        }
        else
        {
            bodyMesh.Mesh = new BoxMesh { Size = new Vector3(0.58f, 0.28f, 0.78f) };
            bodyMesh.Position = new Vector3(0f, 0.14f, 0f);
            bodyMesh.MaterialOverride = new StandardMaterial3D { AlbedoColor = teamColor };

            turretMesh.Mesh = new BoxMesh { Size = new Vector3(0.36f, 0.22f, 0.42f) };
            turretMesh.Position = new Vector3(0f, 0.36f, 0f);
            turretMesh.MaterialOverride = new StandardMaterial3D { AlbedoColor = teamColor.Lightened(0.22f) };
        }

        var hpMat = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.2f, 0.9f, 0.25f),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
        };
        hpFill.MaterialOverride = hpMat;

        return new UnitVisual
        {
            Root = root,
            BodyMesh = bodyMesh,
            TurretMesh = turretMesh,
            SelectionRing = selectionRing,
            HpFill = hpFill,
            HpMaterial = hpMat,
            DefId = u.DefId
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
            Position = new Vector3(0f, heightY, 0f)
        };

        var fillMat = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.2f, 0.9f, 0.25f),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
        };
        var fill = new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(width, 0.1f, 0.1f) },
            MaterialOverride = fillMat,
            Position = new Vector3(0f, heightY + 0.01f, 0f)
        };

        return (bg, fill, fillMat);
    }

    private static void UpdateHpBar(MeshInstance3D hpFill, StandardMaterial3D hpMat, float ratio, float fullWidth)
    {
        float clamped = Mathf.Clamp(ratio, 0f, 1f);
        hpFill.Scale = new Vector3(Mathf.Max(0.02f, clamped), 1f, 1f);
        hpFill.Position = new Vector3(-(1f - clamped) * fullWidth * 0.5f, hpFill.Position.Y, hpFill.Position.Z);
        hpMat.AlbedoColor = clamped > 0.5f
            ? new Color(0.2f, 0.92f, 0.25f)
            : clamped > 0.25f
                ? new Color(0.95f, 0.82f, 0.15f)
                : new Color(0.95f, 0.2f, 0.2f);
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
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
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
        var rallyPoint = SelectedBuilding?.RallyPoint;
        _rallyMarker.Visible = rallyPoint is not null;
        if (rallyPoint is { } tile)
        {
            _rallyMarker.Position = new Vector3(tile.X + 0.5f, 0f, tile.Y + 0.5f);
        }
    }

    private void SpawnAttackTracers(SimSnapshot snapshot)
    {
        foreach (var atk in snapshot.RecentAttacks)
        {
            Vector3 from = MilliToWorld(atk.FromPos, snapshot.MilliPerTile) + new Vector3(0f, 0.45f, 0f);
            Vector3 to = MilliToWorld(atk.ToPos, snapshot.MilliPerTile) + new Vector3(0f, 0.45f, 0f);
            Vector3 diff = to - from;
            float len = diff.Length();
            if (len < 0.05f) continue;

            var mesh = new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(0.08f, 0.08f, len) },
                MaterialOverride = new StandardMaterial3D
                {
                    AlbedoColor = new Color(1f, 0.92f, 0.28f),
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
                },
                Position = (from + to) * 0.5f
            };
            _fxLayer.AddChild(mesh);
            mesh.LookAt(to, Vector3.Up);
            _tracers.Add(new TracerVisual { Mesh = mesh, RemainingSeconds = 0.14 });
        }
    }

    private void UpdateTracers(double delta)
    {
        for (int i = _tracers.Count - 1; i >= 0; i--)
        {
            _tracers[i].RemainingSeconds -= delta;
            if (_tracers[i].RemainingSeconds <= 0.0)
            {
                _tracers[i].Mesh.QueueFree();
                _tracers.RemoveAt(i);
            }
        }
    }

    private Vector3 InterpolatedUnitPos(UnitSnapshot u, float alpha)
    {
        Vector3 prev = MilliToWorld(u.PrevPos, _snapshot.MilliPerTile);
        Vector3 curr = MilliToWorld(u.Pos, _snapshot.MilliPerTile);
        return prev.Lerp(curr, Mathf.Clamp(alpha, 0f, 1f));
    }

    private static Vector3 MilliToWorld(MilliPos pos, int milliPerTile)
    {
        return new Vector3((float)pos.X / milliPerTile, 0f, (float)pos.Y / milliPerTile);
    }

    private static Color GetTeamColor(int ownerId) =>
        ownerId == LocalPlayerId
            ? new Color(0.22f, 0.52f, 0.92f)
            : new Color(0.88f, 0.24f, 0.22f);
}
