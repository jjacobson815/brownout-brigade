using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>
/// Handles left-click/drag green selection box, building placement clicks, and right-click move/attack orders.
/// </summary>
public partial class BoxSelector : Control
{
    private const float SidebarWidthPx = 240f;
    private const float DragThresholdPx = 6f;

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
            int tx = Mathf.FloorToInt(hit.X);
            int ty = Mathf.FloorToInt(hit.Z);
            _sim.UpdateHoveredTile(new Int2(tx, ty));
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
                        var originTile = new Int2(Mathf.FloorToInt(hit.X), Mathf.FloorToInt(hit.Z));
                        if (_sim.CanPlaceBuilding(defId, originTile))
                        {
                            _sim.SubmitCommand(new PlaceBuildingCommand(SimDriver.LocalPlayerId, defId, originTile));
                            _sim.CancelPlacementMode();
                        }
                    }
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

            if (_sim.SelectedUnitIds.Count == 0 || !RaycastGround(mb.Position, out Vector3 hit))
            {
                return;
            }

            int[] unitIds = _sim.SelectedUnitIds.ToArray();
            if (_sim.TryPickEnemyEntityAtWorldPoint(hit, out int targetEntityId))
            {
                _sim.SubmitCommand(new AttackTargetCommand(SimDriver.LocalPlayerId, unitIds, targetEntityId));
            }
            else
            {
                var targetTile = new Int2(Mathf.FloorToInt(hit.X), Mathf.FloorToInt(hit.Z));
                _sim.SubmitCommand(new MoveUnitsCommand(SimDriver.LocalPlayerId, unitIds, targetTile));
            }
        }
    }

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
            rect = new Rect2(_dragEnd - new Vector2(18f, 18f), new Vector2(36f, 36f));
            var hits = _sim.GetPlayerUnitsInScreenRect(rect, _camera);
            if (hits.Count > 0)
            {
                _sim.SetSelectedUnits([hits[0]]);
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
