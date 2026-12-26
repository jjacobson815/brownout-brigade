using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>
/// Handles everything the left button does on the playfield (selection box, selecting, orders, building placement,
/// attack-move/repair/sell clicks), right-click to cancel or deselect, order hotkeys, and the cursor that announces a click.
/// </summary>
public partial class BoxSelector : Control
{
    private const float SidebarWidthPx = 240f;
    private const float DragThresholdPx = 6f;
    private const double MaxClickSeconds = 0.25;

    private SimDriver _sim = null!;
    private OrthoCamera _camera = null!;
    private readonly ControlGroups _controlGroups = new();

    // The left button is down on the playfield. Until this becomes a selection box, releasing it is a click.
    private bool _isPressed;
    private double _pressedSeconds;
    private Vector2 _pressScreenPos;
    private ClickIntent _pressedClick;
    private bool _shiftSelection;
    private bool _doubleSelection;
    private int _lastSelectedClickId;
    private int _lastIdleMinerId;
    private int _lastProductionBuildingId;

    // The box runs from a point on the ground, which stays put while the camera moves, to the cursor.
    private Vector3 _boxAnchor;
    private Vector2 _boxEnd;

    // Hover raycast cache: avoids running building TriangleMesh intersections every frame when nothing moved.
    private Vector2 _lastHoverMouse = new(float.NaN, float.NaN);
    private Vector3 _lastHoverCamPos;
    private float _lastHoverCamSize;
    private SimSnapshot? _lastHoverSnapshot;
    private CursorMode _lastHoverMode;
    private string? _lastHoverPlacing;
    private int _lastHoverSelectionCount = -1;
    private int? _lastHoverSelectedBuilding;
    private bool _lastHoverBoxSelecting;
    private PlayfieldCursor _lastCursor = (PlayfieldCursor)(-1);

    private bool IsBoxSelecting
    {
        get => _sim.IsBoxSelecting;
        set => _sim.IsBoxSelecting = value;
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        _sim = GetParent<SimDriver>();
        _camera = _sim.GetNode<OrthoCamera>("Camera3D");
        MouseCursors.Load();
    }

    public override void _Notification(int what)
    {
        // The button release never arrives if the player switches away mid-drag.
        if (what == NotificationWMWindowFocusOut)
        {
            _lastSelectedClickId = 0;
            if (_isPressed) EndPress();
        }
    }

    public override void _Process(double delta)
    {
        var snap = _sim.CurrentSnapshot;
        if (!ReferenceEquals(_lastHoverSnapshot, snap))
        {
            _controlGroups.Prune(snap);
        }
        Vector2 mouse = GetViewport().GetMousePosition();

        // Every frame, not just on mouse motion: the box also grows when the map scrolls under a resting cursor.
        if (_isPressed)
        {
            _pressedSeconds += delta;
            UpdatePress(mouse);
        }

        Vector3 camPos = _camera.GlobalPosition;
        float camSize = _camera.Size;
        CursorMode mode = _sim.CursorMode;
        string? placing = _sim.PlacingBuildingDefId;
        int selCount = _sim.SelectedUnitIds.Count;
        int? selBuilding = _sim.SelectedBuilding?.Id;
        bool boxSelecting = IsBoxSelecting;

        if (mouse != _lastHoverMouse ||
            camPos != _lastHoverCamPos ||
            camSize != _lastHoverCamSize ||
            !ReferenceEquals(snap, _lastHoverSnapshot) ||
            mode != _lastHoverMode ||
            placing != _lastHoverPlacing ||
            selCount != _lastHoverSelectionCount ||
            selBuilding != _lastHoverSelectedBuilding ||
            boxSelecting != _lastHoverBoxSelecting)
        {
            _lastHoverMouse = mouse;
            _lastHoverCamPos = camPos;
            _lastHoverCamSize = camSize;
            _lastHoverSnapshot = snap;
            _lastHoverMode = mode;
            _lastHoverPlacing = placing;
            _lastHoverSelectionCount = selCount;
            _lastHoverSelectedBuilding = selBuilding;
            _lastHoverBoxSelecting = boxSelecting;

            _sim.UpdateHoveredTile(IsInPlayfield(mouse) && RaycastGround(mouse, out Vector3 hit) ? hit : null);
            PlayfieldCursor cursor = ChooseCursor();
            if (cursor != _lastCursor)
            {
                _lastCursor = cursor;
                MouseCursors.Show(cursor);
            }
        }
    }

    private PlayfieldCursor ChooseCursor()
    {
        if (IsBoxSelecting || _sim.PlacingBuildingDefId is not null || _sim.HoveredClick is not { } click)
        {
            return PlayfieldCursor.Arrow;
        }

        return _sim.CursorMode switch
        {
            CursorMode.AttackMove => PlayfieldCursor.Attack,
            CursorMode.Repair or CursorMode.Sell => PlayfieldCursor.Arrow,
            _ => click.Action switch
            {
                ClickAction.Attack or ClickAction.Bomb => PlayfieldCursor.Attack,
                ClickAction.Move or ClickAction.ReturnToBase or ClickAction.SetRallyPoint => PlayfieldCursor.Move,
                _ => PlayfieldCursor.Arrow
            }
        };
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey { Pressed: true, Echo: false } key)
        {
            if (_sim.GetNode<SidebarUI>("Sidebar/SidebarPanel").TryHandleProductionHotkey(key) ||
                TryHandleGroupHotkey(key) || TryHandleSelectionHotkey(key) || TryHandleHotkey(key.Keycode))
            {
                _lastSelectedClickId = 0;
                GetViewport().SetInputAsHandled();
            }
            return;
        }

        if (@event is not InputEventMouseButton mb)
        {
            return;
        }

        if (!IsInPlayfield(mb.Position) && !_isPressed)
        {
            return;
        }

        if (mb.ButtonIndex == MouseButton.Left)
        {
            if (mb.Pressed)
            {
                if (_sim.PlacingBuildingDefId is { } defId)
                {
                    _lastSelectedClickId = 0;
                    if (RaycastGround(mb.Position, out Vector3 hit))
                    {
                        Int2 originTile = ToTile(hit);
                        if (_sim.CanPlaceBuilding(defId, originTile))
                        {
                            _sim.SubmitCommand(new PlaceBuildingCommand(SimDriver.LocalPlayerId, defId, originTile));
                            _sim.CancelPlacementMode();
                        }
                    }
                    return;
                }

                if (_sim.CursorMode != CursorMode.Select)
                {
                    _lastSelectedClickId = 0;
                    HandleCursorModeClick(mb.Position, mb.ShiftPressed);
                    return;
                }

                BeginPress(mb.Position, mb.ShiftPressed, mb.DoubleClick);
            }
            else if (_isPressed)
            {
                UpdatePress(mb.Position);
                if (IsBoxSelecting)
                {
                    SelectUnitsInBox();
                    _lastSelectedClickId = 0;
                }
                else
                {
                    ExecuteSelectionClick();
                }
                EndPress();
            }
        }
        else if (mb.ButtonIndex == MouseButton.Right && mb.Pressed)
        {
            _lastSelectedClickId = 0;
            if (_isPressed)
            {
                EndPress();
            }
            else if (_sim.PlacingBuildingDefId is not null)
            {
                _sim.CancelPlacementMode();
            }
            else if (_sim.CursorMode != CursorMode.Select)
            {
                _sim.SetCursorMode(CursorMode.Select);
            }
            else
            {
                _sim.SetSelectedUnits([]);
            }
        }
    }

    private void BeginPress(Vector2 screenPos, bool shift, bool doubleClick)
    {
        if (!RaycastGround(screenPos, out Vector3 hit)) return;

        _isPressed = true;
        _pressedSeconds = 0;
        _pressScreenPos = screenPos;
        _boxAnchor = hit;
        // Decided now, because by the time the button comes up the map may have scrolled under the cursor.
        _pressedClick = _sim.ResolveClick(hit);
        _shiftSelection = shift;
        _doubleSelection = false;
        // Only an explicit selection gesture may override normal order resolution (including airborne own units).
        if ((shift || doubleClick) && _sim.TryPickOwnUnitForSelection(hit, out int ownId))
        {
            if (shift || ownId == _lastSelectedClickId)
            {
                _pressedClick = new ClickIntent(ClickAction.SelectUnit, hit, ownId);
                _doubleSelection = doubleClick && !shift && ownId == _lastSelectedClickId;
            }
        }
    }

    /// <summary>Follows the cursor, and turns the press into a selection box once it is no longer a click.</summary>
    private void UpdatePress(Vector2 mouse)
    {
        _boxEnd = ClampToPlayfield(mouse);

        // Scrolling alone also opens a box, but only after a while: near the screen edge the map moves during any click.
        IsBoxSelecting |= mouse.DistanceTo(_pressScreenPos) >= DragThresholdPx ||
                          (_pressedSeconds >= MaxClickSeconds && BoxOnScreen().Size.Length() >= DragThresholdPx);
        QueueRedraw();
    }

    private void EndPress()
    {
        _isPressed = false;
        IsBoxSelecting = false;
        QueueRedraw();
    }

    private Rect2 BoxOnScreen() => MakeNormalizedRect(_camera.UnprojectPosition(_boxAnchor), _boxEnd);

    private void SelectUnitsInBox()
    {
        // An empty box is usually a slipped click. It should not cost the player the selection.
        var unitIds = _sim.GetPlayerUnitsInScreenRect(BoxOnScreen(), _camera);
        if (unitIds.Count > 0)
        {
            _sim.SetSelectedUnits(_shiftSelection ? _sim.SelectedUnitIds.Concat(unitIds) : unitIds);
        }
    }

    private void ExecuteSelectionClick()
    {
        _lastSelectedClickId = 0;
        if (_pressedClick.Action != ClickAction.SelectUnit)
        {
            ExecuteClick(_pressedClick, _shiftSelection);
            return;
        }

        int id = _pressedClick.EntityId;
        var unit = _sim.CurrentSnapshot.Units.FirstOrDefault(u => u.Id == id && u.OwnerId == SimDriver.LocalPlayerId && u.Hp > 0);
        if (unit is null) return; // A unit may die between button press and release.

        if (_shiftSelection)
        {
            var next = _sim.SelectedUnitIds.ToHashSet();
            if (!next.Add(id)) next.Remove(id);
            _sim.SetSelectedUnits(next);
        }
        else if (_doubleSelection)
        {
            Vector2 size = GetViewport().GetVisibleRect().Size;
            var playfield = new Rect2(0, 0, Mathf.Max(0, size.X - SidebarWidthPx), size.Y);
            _sim.SetSelectedUnits(_sim.GetPlayerUnitsInScreenRect(playfield, _camera, unit.DefId));
        }
        else
        {
            ExecuteClick(_pressedClick);
            _lastSelectedClickId = id;
        }
    }

    private void ExecuteClick(ClickIntent click, bool queue = false)
    {
        int[] unitIds = _sim.SelectedUnitIds.ToArray();
        switch (click.Action)
        {
            case ClickAction.Deselect:
                _sim.SetSelectedUnits([]);
                break;
            case ClickAction.SelectUnit:
                _sim.SetSelectedUnits([click.EntityId]);
                break;
            case ClickAction.SelectBuilding:
                _sim.SelectBuilding(click.EntityId);
                break;
            case ClickAction.SetRallyPoint when _sim.SelectedBuilding is { } producer:
                _sim.SubmitCommand(new SetRallyPointCommand(SimDriver.LocalPlayerId, producer.Id, ToTile(click.Point)));
                break;
            case ClickAction.Move:
                _sim.SubmitCommand(queue
                    ? new QueueMoveUnitsCommand(SimDriver.LocalPlayerId, unitIds, ToTile(click.Point))
                    : new MoveUnitsCommand(SimDriver.LocalPlayerId, unitIds, ToTile(click.Point)));
                break;
            case ClickAction.Attack:
                if (!queue || !_sim.IsOnlyAircraftSelected)
                    _sim.SubmitCommand(queue
                        ? new QueueAttackTargetCommand(SimDriver.LocalPlayerId, unitIds, click.EntityId)
                        : new AttackTargetCommand(SimDriver.LocalPlayerId, unitIds, click.EntityId));
                break;
            case ClickAction.Bomb:
                if (!queue) _sim.SubmitCommand(new AirStrikeCommand(SimDriver.LocalPlayerId, unitIds, _sim.ToStrikeTile(click.Point)));
                break;
            case ClickAction.ReturnToBase:
                if (!queue) _sim.SubmitCommand(new StopCommand(SimDriver.LocalPlayerId, unitIds));
                break;
        }
    }

    private bool TryHandleGroupHotkey(InputEventKey key)
    {
        int group = (int)key.Keycode - (int)Key.Key1;
        if (group < 0 || group >= 9 || key.AltPressed || key.MetaPressed || key.ShiftPressed) return false;
        SimSnapshot snapshot = _sim.CurrentSnapshot;
        if (key.CtrlPressed)
        {
            _controlGroups.Assign(group, _sim.SelectedUnitIds, snapshot);
        }
        else
        {
            var recall = _controlGroups.Recall(group, snapshot, Time.GetTicksMsec());
            if (recall.Members.Length == 0) return true;
            _sim.CancelPlacementMode();
            _sim.SetCursorMode(CursorMode.Select);
            _sim.SetSelectedUnits(recall.Members);
            if (recall.Center is { } center)
                _camera.FocusOnWorldPosition(new Vector3(center.X / (float)snapshot.MilliPerTile, 0,
                    center.Y / (float)snapshot.MilliPerTile), setAsHome: false);
        }
        return true;
    }

    private bool TryHandleSelectionHotkey(InputEventKey key)
    {
        if (key.CtrlPressed || key.AltPressed || key.MetaPressed || key.ShiftPressed) return false;
        switch (key.Keycode)
        {
            case Key.F:
                ResetSelectionGesture();
                _sim.SetSelectedUnits(_sim.FightingUnitIds());
                return true;
            case Key.I:
                SelectNextIdleMiner();
                return true;
            default:
                return false;
        }
    }

    /// <summary>Both the I shortcut and the sidebar button use the same selection cycle.</summary>
    public void SelectNextIdleMiner()
    {
        if (_sim.NextIdleMiner(_lastIdleMinerId) is not { } miner) return;
        ResetSelectionGesture();
        _lastIdleMinerId = miner.Id;
        _sim.SetSelectedUnits([miner.Id]);
        int milli = _sim.CurrentSnapshot.MilliPerTile;
        _camera.FocusOnWorldPosition(new Vector3(miner.Pos.X / (float)milli, 0, miner.Pos.Y / (float)milli), setAsHome: false);
    }

    public void SelectNextProductionBuilding()
    {
        var own = _sim.CurrentSnapshot.Buildings.Where(b => b.OwnerId == SimDriver.LocalPlayerId &&
            b.Hp > 0 && b.IsProducer && !b.IsRemembered).OrderBy(b => b.Id).ToArray();
        var building = own.FirstOrDefault(b => b.Id > _lastProductionBuildingId) ?? own.FirstOrDefault();
        if (building is null) return;
        ResetSelectionGesture();
        _lastProductionBuildingId = building.Id;
        _sim.SelectBuilding(building.Id);
        _camera.FocusOnWorldPosition(new Vector3(building.OriginTile.X + building.Footprint.X / 2f, 0,
            building.OriginTile.Y + building.Footprint.Y / 2f), setAsHome: false);
    }

    private void ResetSelectionGesture()
    {
        if (_isPressed) EndPress();
        _sim.CancelPlacementMode();
        _sim.SetCursorMode(CursorMode.Select);
    }

    private bool TryHandleHotkey(Key keycode)
    {
        switch (keycode)
        {
            case Key.A when _sim.SelectedUnitIds.Count > 0:
                _sim.SetCursorMode(CursorMode.AttackMove);
                return true;

            case Key.S when _sim.SelectedUnitIds.Count > 0:
                _sim.SubmitCommand(new StopCommand(SimDriver.LocalPlayerId, _sim.SelectedUnitIds.ToArray()));
                _sim.SetCursorMode(CursorMode.Select);
                return true;

            case Key.Escape when _isPressed:
                EndPress();
                return true;

            case Key.Escape when _sim.CursorMode != CursorMode.Select || _sim.PlacingBuildingDefId is not null:
                _sim.SetCursorMode(CursorMode.Select);
                _sim.CancelPlacementMode();
                return true;

            case Key.Escape:
                _sim.OpenPauseMenu();
                return true;

            default:
                return false;
        }
    }

    private void HandleCursorModeClick(Vector2 screenPos, bool queue)
    {
        if (!RaycastGround(screenPos, out Vector3 hit))
        {
            return;
        }

        if (_sim.CursorMode == CursorMode.AttackMove)
        {
            // Only a click right on an enemy focuses it. Near one, the group must still fight its way there.
            int[] unitIds = _sim.SelectedUnitIds.ToArray();
            if (_sim.TryPickEnemyUnderCursor(hit, out int targetEntityId))
            {
                if (!queue || !_sim.IsOnlyAircraftSelected)
                    _sim.SubmitCommand(queue
                        ? new QueueAttackTargetCommand(SimDriver.LocalPlayerId, unitIds, targetEntityId)
                        : new AttackTargetCommand(SimDriver.LocalPlayerId, unitIds, targetEntityId));
            }
            else
            {
                // Each command only reaches the units that can carry it out: jets bomb the spot, the rest advance on it.
                if (queue)
                {
                    if (!_sim.IsOnlyAircraftSelected)
                        _sim.SubmitCommand(new QueueAttackMoveCommand(SimDriver.LocalPlayerId, unitIds, ToTile(hit)));
                }
                else
                {
                    _sim.SubmitCommand(new AttackMoveCommand(SimDriver.LocalPlayerId, unitIds, ToTile(hit)));
                    _sim.SubmitCommand(new AirStrikeCommand(SimDriver.LocalPlayerId, unitIds, _sim.ToStrikeTile(hit)));
                }
            }
            _sim.SetCursorMode(CursorMode.Select);
            return;
        }

        // Repair and Sell stay active so several buildings can be clicked in a row.
        if (_sim.TryPickOwnBuildingAtWorldPoint(hit, out int buildingId))
        {
            _sim.SubmitCommand(_sim.CursorMode == CursorMode.Sell
                ? new SellBuildingCommand(SimDriver.LocalPlayerId, buildingId)
                : new RepairBuildingCommand(SimDriver.LocalPlayerId, buildingId));
        }
    }

    private static Int2 ToTile(Vector3 worldPoint) =>
        new(Mathf.FloorToInt(worldPoint.X), Mathf.FloorToInt(worldPoint.Z));

    public override void _Draw()
    {
        if (!IsBoxSelecting) return;

        Rect2 rect = BoxOnScreen();
        DrawRect(rect, new Color(0.15f, 0.95f, 0.25f, 0.16f), filled: true);
        DrawRect(rect, new Color(0.2f, 1.0f, 0.3f, 0.9f), filled: false, width: 2f);
    }

    private bool RaycastGround(Vector2 screenPos, out Vector3 hitPoint)
    {
        Vector3 origin = _camera.ProjectRayOrigin(screenPos);
        Vector3 dir = _camera.ProjectRayNormal(screenPos);
        var groundPlane = new Plane(Vector3.Up, 0f);
        Vector3? hit = groundPlane.IntersectsRay(origin, dir);
        if (hit.HasValue)
        {
            hitPoint = hit.Value;
            return true;
        }

        hitPoint = Vector3.Zero;
        return false;
    }

    private bool IsInPlayfield(Vector2 screenPos)
    {
        Vector2 size = GetViewport().GetVisibleRect().Size;
        return screenPos.X >= 0f && screenPos.X < size.X - SidebarWidthPx &&
               screenPos.Y >= 0f && screenPos.Y <= size.Y;
    }

    private Vector2 ClampToPlayfield(Vector2 screenPos)
    {
        Vector2 size = GetViewport().GetVisibleRect().Size;
        return new Vector2(
            Mathf.Clamp(screenPos.X, 0f, size.X - SidebarWidthPx),
            Mathf.Clamp(screenPos.Y, 0f, size.Y));
    }

    private static Rect2 MakeNormalizedRect(Vector2 a, Vector2 b)
    {
        float x = Mathf.Min(a.X, b.X);
        float y = Mathf.Min(a.Y, b.Y);
        float w = Mathf.Abs(b.X - a.X);
        float h = Mathf.Abs(b.Y - a.Y);
        return new Rect2(x, y, w, h);
    }
}
