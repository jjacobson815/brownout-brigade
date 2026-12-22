using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>
/// Handles the green selection box, building placement, attack-move/repair/sell clicks, order hotkeys,
/// and right-click move/attack/air strike/rally orders.
/// </summary>
public partial class BoxSelector : Control
{
    private const float SidebarWidthPx = 240f;
    private const float DragThresholdPx = 6f;
    private const float MinClickReachPx = 18f;
    private const float ClickReachTiles = 0.6f;

    private SimDriver _sim = null!;
    private Camera3D _camera = null!;
    private bool _isDragging;
    private Vector2 _dragStart;
    private Vector2 _dragEnd;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        _sim = GetParent<SimDriver>();
        _camera = _sim.GetNode<Camera3D>("Camera3D");
    }

    public override void _Process(double delta)
    {
        Vector2 mouse = GetViewport().GetMousePosition();
        if (!IsInPlayfield(mouse))
        {
            _sim.UpdateHoveredTile(null);
            return;
        }

        if (RaycastGround(mouse, out Vector3 hit))
        {
            _sim.UpdateHoveredTile(hit);
        }
        else
        {
            _sim.UpdateHoveredTile(null);
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseMotion mm && _isDragging)
        {
            _dragEnd = ClampToPlayfield(mm.Position);
            QueueRedraw();
            return;
        }

        if (@event is InputEventKey { Pressed: true, Echo: false } key)
        {
            if (TryHandleHotkey(key.Keycode))
            {
                GetViewport().SetInputAsHandled();
            }
            return;
        }

        if (@event is not InputEventMouseButton mb)
        {
            return;
        }

        if (!IsInPlayfield(mb.Position) && !_isDragging)
        {
            return;
        }

        if (mb.ButtonIndex == MouseButton.Left)
        {
            if (mb.Pressed)
            {
                if (_sim.PlacingBuildingDefId is { } defId)
                {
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
                    HandleCursorModeClick(mb.Position);
                    return;
                }

                _isDragging = true;
                _dragStart = mb.Position;
                _dragEnd = mb.Position;
                QueueRedraw();
            }
            else if (_isDragging)
            {
                _isDragging = false;
                _dragEnd = ClampToPlayfield(mb.Position);
                FinishSelection();
                QueueRedraw();
            }
        }
        else if (mb.ButtonIndex == MouseButton.Right && mb.Pressed)
        {
            if (_sim.PlacingBuildingDefId is not null)
            {
                _sim.CancelPlacementMode();
                return;
            }

            if (_sim.CursorMode != CursorMode.Select)
            {
                _sim.SetCursorMode(CursorMode.Select);
                return;
            }

            if (!RaycastGround(mb.Position, out Vector3 hit))
            {
                return;
            }

            if (_sim.SelectedBuilding is { IsProducer: true } producer && !_sim.Rules.GetBuilding(producer.DefId).IsAirfield)
            {
                _sim.SubmitCommand(new SetRallyPointCommand(SimDriver.LocalPlayerId, producer.Id, ToTile(hit)));
                return;
            }

            if (_sim.SelectedUnitIds.Count == 0)
            {
                return;
            }

            int[] unitIds = _sim.SelectedUnitIds.ToArray();
            if (_sim.IsOnlyAircraftSelected)
            {
                _sim.SubmitCommand(_sim.ResolveJetOrder(hit, out int strikeTargetId) switch
                {
                    JetOrder.Attack => new AttackTargetCommand(SimDriver.LocalPlayerId, unitIds, strikeTargetId),
                    JetOrder.Bomb => new AirStrikeCommand(SimDriver.LocalPlayerId, unitIds, _sim.ToStrikeTile(hit)),
                    _ => new StopCommand(SimDriver.LocalPlayerId, unitIds)
                });
            }
            else if (_sim.TryPickEnemyEntityAtWorldPoint(hit, out int targetEntityId))
            {
                _sim.SubmitCommand(new AttackTargetCommand(SimDriver.LocalPlayerId, unitIds, targetEntityId));
            }
            else
            {
                _sim.SubmitCommand(new MoveUnitsCommand(SimDriver.LocalPlayerId, unitIds, ToTile(hit)));
            }
        }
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

            case Key.Escape when _sim.CursorMode != CursorMode.Select || _sim.PlacingBuildingDefId is not null:
                _sim.SetCursorMode(CursorMode.Select);
                _sim.CancelPlacementMode();
                return true;

            default:
                return false;
        }
    }

    private void HandleCursorModeClick(Vector2 screenPos)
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
                _sim.SubmitCommand(new AttackTargetCommand(SimDriver.LocalPlayerId, unitIds, targetEntityId));
            }
            else
            {
                // Each command only reaches the units that can carry it out: jets bomb the spot, the rest advance on it.
                _sim.SubmitCommand(new AttackMoveCommand(SimDriver.LocalPlayerId, unitIds, ToTile(hit)));
                _sim.SubmitCommand(new AirStrikeCommand(SimDriver.LocalPlayerId, unitIds, _sim.ToStrikeTile(hit)));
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
        if (!_isDragging) return;

        Rect2 rect = MakeNormalizedRect(_dragStart, _dragEnd);
        DrawRect(rect, new Color(0.15f, 0.95f, 0.25f, 0.16f), filled: true);
        DrawRect(rect, new Color(0.2f, 1.0f, 0.3f, 0.9f), filled: false, width: 2f);
    }

    private void FinishSelection()
    {
        Rect2 rect = MakeNormalizedRect(_dragStart, _dragEnd);
        if (rect.Size.X < DragThresholdPx && rect.Size.Y < DragThresholdPx)
        {
            float pxPerTile = GetViewport().GetVisibleRect().Size.Y / _camera.Size;
            float reach = Mathf.Max(MinClickReachPx, ClickReachTiles * pxPerTile);
            if (_sim.PickPlayerUnitNear(_dragEnd, reach, _camera) is { } unitId)
            {
                _sim.SetSelectedUnits([unitId]);
            }
            else if (RaycastGround(_dragEnd, out Vector3 hit) &&
                     _sim.TryPickOwnBuildingAtWorldPoint(hit, out int buildingId))
            {
                _sim.SelectBuilding(buildingId);
            }
            else
            {
                _sim.SetSelectedUnits([]);
            }
            return;
        }

        var selected = _sim.GetPlayerUnitsInScreenRect(rect, _camera);
        _sim.SetSelectedUnits(selected);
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
