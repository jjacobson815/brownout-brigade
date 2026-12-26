using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Vision;

namespace Rts.GodotApp;

/// <summary>Player-filtered, north-up overview. No access to SimWorld or unfiltered snapshots.</summary>
public partial class Minimap : Control
{
    private static readonly Color Unexplored = new(0.035f, 0.045f, 0.055f);
    private static readonly Color Explored = new(0.16f, 0.20f, 0.19f);
    private static readonly Color VisibleGround = new(0.32f, 0.39f, 0.34f);
    private static readonly Color Ore = new(0.92f, 0.72f, 0.22f);
    private TeamPalette _palette = TeamPalette.Standard;
    private readonly Vector2[] _diamond = new Vector2[4];
    private readonly Vector2[] _outline = new Vector2[5];
    private readonly Vector3[] _viewCornersWorld = new Vector3[4];
    private readonly Vector2[] _viewFrame = new Vector2[4];
    private Vector3 _lastCameraPos;
    private float _lastCameraSize;

    public void SetPalette(TeamPalette palette)
    {
        _palette = palette;
        TooltipText = "Minimap: circle = our units, square = our buildings, diamond = enemy. Click or drag.";
        QueueRedraw();
    }

    private void DrawEnemyDiamond(Vector2 center, Vector2 half, Color color)
    {
        _diamond[0] = center + new Vector2(0, -half.Y);
        _diamond[1] = center + new Vector2(half.X, 0);
        _diamond[2] = center + new Vector2(0, half.Y);
        _diamond[3] = center + new Vector2(-half.X, 0);
        DrawColoredPolygon(_diamond, color);
        _diamond.CopyTo(_outline, 0);
        _outline[4] = _outline[0];
        DrawPolyline(_outline, Unexplored, 1f, true);
    }

    private SimSnapshot? _snapshot;
    private AttackAlertTracker? _attackAlerts;
    private OrthoCamera _camera = null!;
    private bool _dragging;

    public void Initialize(OrthoCamera camera)
    {
        _camera = camera;
        CustomMinimumSize = new Vector2(0, 142);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        MouseFilter = MouseFilterEnum.Stop;
        MouseDefaultCursorShape = CursorShape.PointingHand;
        FocusMode = FocusModeEnum.None;
        SetPalette(TeamPalette.Standard);
    }

    public override void _Process(double delta)
    {
        if (_camera is null || _snapshot is null) return;
        if (_camera.GlobalPosition != _lastCameraPos || !Mathf.IsEqualApprox(_camera.Size, _lastCameraSize))
        {
            _lastCameraPos = _camera.GlobalPosition;
            _lastCameraSize = _camera.Size;
            QueueRedraw();
        }
    }

    public void SetSnapshot(SimSnapshot snapshot, AttackAlertTracker? attackAlerts = null)
    {
        if (ReferenceEquals(snapshot, _snapshot) && ReferenceEquals(attackAlerts, _attackAlerts)) return;
        _snapshot = snapshot;
        _attackAlerts = attackAlerts;
        QueueRedraw();
    }

    // Fail closed: a caller cannot accidentally reveal the omniscient simulation snapshot.
    internal static IEnumerable<BuildingSnapshot> VisibleBuildings(SimSnapshot snapshot) =>
        snapshot.ViewerPlayerId == SimDriver.LocalPlayerId
            ? snapshot.Buildings.Where(b => b.Hp > 0 && !b.IsRemembered)
            : Enumerable.Empty<BuildingSnapshot>();

    internal static IEnumerable<UnitSnapshot> VisibleUnits(SimSnapshot snapshot) =>
        snapshot.ViewerPlayerId == SimDriver.LocalPlayerId
            ? snapshot.Units.Where(u => u.Hp > 0)
            : Enumerable.Empty<UnitSnapshot>();

    internal static IEnumerable<AttackAlert> VisibleAttackAlerts(SimSnapshot snapshot, AttackAlertTracker tracker) =>
        snapshot.ViewerPlayerId == SimDriver.LocalPlayerId && snapshot.Visibility is { } visibility
            ? tracker.Active(snapshot.CurrentTick).Where(a => visibility.GetState(a.Position.ToTile(snapshot.MilliPerTile)) == VisibilityState.Visible)
            : Enumerable.Empty<AttackAlert>();

    private Rect2 MapRect(SimSnapshot snap)
    {
        const float margin = 2f;
        float scale = Mathf.Max(0f, Mathf.Min((Size.X - margin * 2) / snap.MapWidth, (Size.Y - margin * 2) / snap.MapHeight));
        Vector2 dimensions = new(snap.MapWidth * scale, snap.MapHeight * scale);
        return new Rect2((Size - dimensions) * 0.5f, dimensions);
    }

    private static Color GroundColor(VisibilityState state) => state switch
    {
        VisibilityState.Visible => VisibleGround,
        VisibilityState.Explored => Explored,
        _ => Unexplored
    };

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), Unexplored);
        if (_snapshot is not { ViewerPlayerId: SimDriver.LocalPlayerId, Visibility: { } visibility } snap) return;
        Rect2 map = MapRect(snap);
        if (map.Size.X <= 0 || map.Size.Y <= 0) return;
        Vector2 tile = map.Size / new Vector2(snap.MapWidth, snap.MapHeight);

        // Draw contiguous visibility runs rather than issuing thousands of separate tile draws.
        for (int y = 0; y < snap.MapHeight; y++)
        {
            int start = 0;
            VisibilityState state = visibility.GetState(new Int2(0, y));
            for (int x = 1; x <= snap.MapWidth; x++)
            {
                VisibilityState next = x < snap.MapWidth ? visibility.GetState(new Int2(x, y)) : VisibilityState.Unexplored;
                if (x < snap.MapWidth && next == state) continue;
                DrawRect(new Rect2(map.Position + new Vector2(start * tile.X, y * tile.Y),
                    new Vector2((x - start) * tile.X, tile.Y)), GroundColor(state));
                start = x;
                state = next;
            }
        }
        // Ore comes from the viewer's known map, never the real map. Unexplored tiles remain black.
        foreach (var ore in snap.OreTiles)
        {
            if (visibility.GetState(ore.Tile) == VisibilityState.Unexplored) continue;
            DrawRect(new Rect2(map.Position + new Vector2(ore.Tile.X * tile.X, ore.Tile.Y * tile.Y), tile), Ore);
        }
        foreach (var building in VisibleBuildings(snap))
        {
            Vector2 origin = map.Position + new Vector2(building.OriginTile.X * tile.X, building.OriginTile.Y * tile.Y);
            Vector2 size = new(building.Footprint.X * tile.X, building.Footprint.Y * tile.Y);
            bool own = building.OwnerId == SimDriver.LocalPlayerId;
            Color color = TeamPalettePreferences.MinimapColor(_palette, own, building: true);
            if (own)
            {
                DrawRect(new Rect2(origin, size), color);
                DrawRect(new Rect2(origin, size), Unexplored, false, 1f);
            }
            else DrawEnemyDiamond(origin + size * .5f, new Vector2(Mathf.Max(3, size.X * .5f), Mathf.Max(3, size.Y * .5f)), color);
        }
        foreach (var unit in VisibleUnits(snap))
        {
            Vector2 center = map.Position + new Vector2(unit.Pos.X / (float)snap.MilliPerTile * tile.X, unit.Pos.Y / (float)snap.MilliPerTile * tile.Y);
            float radius = Mathf.Clamp(tile.X * .7f, 2f, 4f);
            bool own = unit.OwnerId == SimDriver.LocalPlayerId;
            Color color = TeamPalettePreferences.MinimapColor(_palette, own, building: false);
            if (own)
            {
                DrawCircle(center, radius + .6f, Unexplored);
                DrawCircle(center, radius, color);
            }
            else DrawEnemyDiamond(center, Vector2.One * (radius + .65f), color);
        }
        if (_attackAlerts is { } alerts)
        {
            // Never paint a marker in current fog; its own-victim location remains available to the camera shortcut.
            foreach (var alert in VisibleAttackAlerts(snap, alerts))
            {
                Vector2 center = map.Position + new Vector2(alert.Position.X / (float)snap.MilliPerTile * tile.X,
                    alert.Position.Y / (float)snap.MilliPerTile * tile.Y);
                bool bright = ((alerts.ClockForDisplay(snap.CurrentTick) - alert.Tick) / 5) % 2 == 0;
                // A stroke changes size as well as brightness; color is not the only cue.
                DrawArc(center, bright ? 9f : 6f, 0, Mathf.Tau, 24,
                    bright ? new Color("#ffbf54") : new Color("#ff8750"), 2f, true);
            }
        }
        if (_camera is not null && _camera.TryGetGroundViewCorners(_viewCornersWorld))
        {
            for (int i = 0; i < 4; i++)
                _viewFrame[i] = map.Position + new Vector2(_viewCornersWorld[i].X * tile.X, _viewCornersWorld[i].Z * tile.Y);
            for (int i = 0; i < 4; i++)
            {
                Vector2 from = _viewFrame[i], to = _viewFrame[(i + 1) % 4];
                if (ClipViewEdge(map, ref from, ref to))
                    DrawLine(from, to, new Color(0.95f, 0.98f, 1f, 0.85f), 1.4f, true);
            }
        }
        DrawRect(map, new Color(0.57f, 0.62f, 0.64f), filled: false, width: 1f);
    }

    // Clip each original edge, not its endpoints independently. The visible
    // portion stays on the same projected line; outside edges draw nothing.
    internal static bool ClipViewEdge(Rect2 map, ref Vector2 from, ref Vector2 to)
    {
        Vector2 delta = to - from;
        float enter = 0, exit = 1;
        if (!ClipAxis(from.X, delta.X, map.Position.X, map.End.X, ref enter, ref exit) ||
            !ClipAxis(from.Y, delta.Y, map.Position.Y, map.End.Y, ref enter, ref exit)) return false;
        to = from + exit * delta;
        from += enter * delta;
        return true;
    }

    private static bool ClipAxis(float origin, float direction, float min, float max, ref float enter, ref float exit)
    {
        if (Mathf.IsZeroApprox(direction)) return origin >= min && origin <= max;
        float a = (min - origin) / direction, b = (max - origin) / direction;
        if (a > b) (a, b) = (b, a);
        enter = Mathf.Max(enter, a);
        exit = Mathf.Min(exit, b);
        return enter <= exit;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMWindowFocusOut) _dragging = false;
        if (what == NotificationResized) QueueRedraw();
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
        {
            _dragging = button.Pressed;
            if (_dragging) MoveCamera(button.Position);
            AcceptEvent();
        }
        else if (@event is InputEventMouseMotion motion && _dragging)
        {
            _dragging = (motion.ButtonMask & MouseButtonMask.Left) != 0;
            if (_dragging) MoveCamera(motion.Position);
            AcceptEvent();
        }
    }

    internal Vector3? WorldPositionAt(Vector2 position)
    {
        if (_snapshot is not { ViewerPlayerId: SimDriver.LocalPlayerId } snap) return null;
        Rect2 map = MapRect(snap);
        if (map.Size.X <= 0 || map.Size.Y <= 0) return null;
        Vector2 relative = ((position - map.Position) / map.Size).Clamp(Vector2.Zero, Vector2.One);
        return new Vector3(relative.X * snap.MapWidth, 0, relative.Y * snap.MapHeight);
    }

    private void MoveCamera(Vector2 position)
    {
        if (WorldPositionAt(position) is { } world) _camera.FocusOnWorldPosition(world, setAsHome: false);
    }
}
