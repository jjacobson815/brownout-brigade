using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>Local presentation for the latest submitted order and selected/placing building. No simulation mutations.</summary>
public partial class OrderVisuals : Node3D
{
    private const float OrderSeconds = 0.9f;
    private MeshInstance3D _move = null!, _attackMove = null!, _attack = null!, _rallyLine = null!, _range = null!;
    private MeshInstance3D? _activeOrder;
    private Int2 _orderTile;
    private float _remaining;
    private int[]? _queuedPreviewIds;
    private ImmediateMesh _rangeMesh = null!;
    private (float X, float Y, float Radius) _rangeShape;
    private MeshInstance3D _queuedLine = null!;
    private ImmediateMesh _queuedLineMesh = null!;
    private readonly List<(Node3D Root, MeshInstance3D Icon, Label3D Number)> _queueMarkers = new();
    private readonly HashSet<int> _queuedSelection = new();
    private SimSnapshot? _queuedView;

    public override void _Ready()
    {
        _move = Mark("MoveOrder", new Color("#74f199"), mesh =>
        {
            // Four equal strokes converge on an open center: a destination, not a travel direction.
            Stroke(mesh, new(0, .90f), new(0, .30f), .13f);
            Stroke(mesh, new(0, -.90f), new(0, -.30f), .13f);
            Stroke(mesh, new(.90f, 0), new(.30f, 0), .13f);
            Stroke(mesh, new(-.90f, 0), new(-.30f, 0), .13f);
        });
        _attackMove = Mark("AttackMoveOrder", new Color("#ffd36d"), mesh =>
        {
            Vector2[] diamond = [new(0, -1), new(1, 0), new(0, 1), new(-1, 0)];
            for (int i = 0; i < diamond.Length; i++) Stroke(mesh, diamond[i], diamond[(i + 1) % diamond.Length], .13f);
            Stroke(mesh, new(0, .50f), new(0, -.5f), .12f);
            Stroke(mesh, new(-.30f, -.12f), new(0, -.5f), .12f);
            Stroke(mesh, new(0, -.5f), new(.30f, -.12f), .12f);
        });
        _attack = Mark("AttackOrder", new Color("#ff796b"), mesh =>
        {
            const int n = 32;
            for (int i = 0; i < n; i++)
            {
                float a = i * Mathf.Tau / n, b = (i + 1) * Mathf.Tau / n;
                Stroke(mesh, new Vector2(Mathf.Cos(a), Mathf.Sin(a)), new Vector2(Mathf.Cos(b), Mathf.Sin(b)), .12f);
            }
            Stroke(mesh, new(-.62f, -.62f), new(.62f, .62f), .13f);
            Stroke(mesh, new(-.62f, .62f), new(.62f, -.62f), .13f);
        });
        _rallyLine = new MeshInstance3D { Name = "RallyLine", Visible = false,
            Mesh = new BoxMesh { Size = new Vector3(.09f, .025f, 1) },
            MaterialOverride = Material(new Color("#99f6b3")), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(_rallyLine);
        _rangeMesh = new ImmediateMesh();
        _range = new MeshInstance3D { Name = "DefenseRange", Visible = false, Mesh = _rangeMesh,
            MaterialOverride = Material(new Color("#f9d477")), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(_range);
        _queuedLineMesh = new ImmediateMesh();
        _queuedLine = new MeshInstance3D { Name = "QueuedOrderLine", Visible = false, Mesh = _queuedLineMesh,
            Position = new Vector3(0, .11f, 0), MaterialOverride = Material(new Color("#d5edf0b0")),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(_queuedLine);
    }

    private static StandardMaterial3D Material(Color color) => new()
    {
        AlbedoColor = color, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha, NoDepthTest = true,
        CullMode = BaseMaterial3D.CullModeEnum.Disabled
    };

    private MeshInstance3D Mark(string name, Color color, Action<ImmediateMesh> draw)
    {
        var mesh = new ImmediateMesh();
        mesh.SurfaceBegin(Mesh.PrimitiveType.Triangles);
        draw(mesh);
        mesh.SurfaceEnd();
        var instance = new MeshInstance3D { Name = name, Visible = false, Mesh = mesh,
            MaterialOverride = Material(color), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(instance);
        return instance;
    }

    // Thick planar geometry rather than platform-dependent one-pixel GL lines.
    private static void Stroke(ImmediateMesh mesh, Vector2 a, Vector2 b, float width)
    {
        Vector2 d = b - a;
        if (d.LengthSquared() < 0.000001f) return;
        Vector2 normal = new Vector2(-d.Y, d.X).Normalized() * (width * .5f);
        void V(Vector2 p) => mesh.SurfaceAddVertex(new Vector3(p.X, 0, p.Y));
        V(a + normal); V(a - normal); V(b + normal);
        V(b + normal); V(a - normal); V(b - normal);
    }

    private static bool IsVisible(SimSnapshot view, Int2 tile) =>
        view.ViewerPlayerId == SimDriver.LocalPlayerId && view.Visibility is { } visibility &&
        visibility.GetState(tile) == Rts.Core.Vision.VisibilityState.Visible;

    public void ObserveSubmission(ISimCommand command, SimSnapshot view)
    {
        if (command.PlayerId != SimDriver.LocalPlayerId || view.ViewerPlayerId != SimDriver.LocalPlayerId ||
            view.Match.Phase == MatchPhase.Ended) return;
        // A queued click is an acknowledgement of submission, like the ordinary short marker.
        // The persistent line below is derived only from accepted Core state.
        int[]? queuePreviewIds = null;
        if (command is IQueuedGroundCommand queued)
        {
            int[] ground = view.Units.Where(u => u.OwnerId == SimDriver.LocalPlayerId &&
                u.Hp > 0 && u.Aircraft is null && queued.UnitIds.Contains(u.Id)).Select(u => u.Id).ToArray();
            if (ground.Length == 0) return;
            queuePreviewIds = ground;
            command = command switch
            {
                QueueMoveUnitsCommand move => new MoveUnitsCommand(move.PlayerId, ground, move.TargetTile),
                QueueAttackMoveCommand move => new AttackMoveCommand(move.PlayerId, ground, move.TargetTile),
                QueueAttackTargetCommand attack => new AttackTargetCommand(attack.PlayerId, ground, attack.TargetEntityId),
                _ => command
            };
        }
        MeshInstance3D marker;
        Vector3 position;
        IReadOnlyList<int> ids;
        switch (command)
        {
            case MoveUnitsCommand move:
                marker = _move; ids = move.UnitIds;
                position = new Vector3(move.TargetTile.X + .5f, .09f, move.TargetTile.Y + .5f);
                break;
            case AttackMoveCommand attackMove:
                marker = _attackMove; ids = attackMove.UnitIds;
                position = new Vector3(attackMove.TargetTile.X + .5f, .09f, attackMove.TargetTile.Y + .5f);
                break;
            case AttackTargetCommand attack:
                ClearOrder();
                marker = _attack; ids = attack.UnitIds;
                // Only a currently visible enemy, from this player's filtered snapshot. Never track a hidden target.
                var unit = view.Units.FirstOrDefault(u => u.Id == attack.TargetEntityId && u.OwnerId != SimDriver.LocalPlayerId && u.Hp > 0);
                var building = view.Buildings.FirstOrDefault(b => b.Id == attack.TargetEntityId && b.OwnerId != SimDriver.LocalPlayerId &&
                    b.Hp > 0 && !b.IsRemembered);
                if (unit is not null)
                    position = new Vector3(unit.Pos.X / (float)view.MilliPerTile, .09f, unit.Pos.Y / (float)view.MilliPerTile);
                else if (building is not null)
                    position = new Vector3(building.OriginTile.X + building.Footprint.X * .5f, .09f, building.OriginTile.Y + building.Footprint.Y * .5f);
                else return;
                break;
            case StopCommand:
                ClearOrder();
                return;
            default: return;
        }

        ClearOrder();
        var tile = new Int2(Mathf.FloorToInt(position.X), Mathf.FloorToInt(position.Z));
        if (!IsVisible(view, tile) || !view.Units.Any(u => u.OwnerId == SimDriver.LocalPlayerId && u.Hp > 0 && ids.Contains(u.Id))) return;
        marker.Position = position;
        marker.Visible = true;
        _activeOrder = marker;
        _orderTile = tile;
        _remaining = OrderSeconds;
        _queuedPreviewIds = queuePreviewIds;
    }

    /// <summary>Persistent, grouped line for selected living own ground units only. All destinations are
    /// either the player's own orders or currently visible target coordinates from the filtered snapshot.</summary>
    public void SetQueuedOrders(SimSnapshot view, IReadOnlyCollection<int> selected)
    {
        if (ReferenceEquals(_queuedView, view) && _queuedSelection.SetEquals(selected)) return;
        _queuedView = view;
        _queuedSelection.Clear();
        _queuedSelection.UnionWith(selected);
        if (_queuedPreviewIds is { } preview && !preview.Any(selected.Contains)) ClearOrder();
        foreach (var marker in _queueMarkers) marker.Root.Visible = false;
        _queuedLine.Visible = false;
        _queuedLineMesh.ClearSurfaces();
        if (view.ViewerPlayerId != SimDriver.LocalPlayerId || view.Match.Phase == MatchPhase.Ended || selected.Count == 0)
            return;

        var owners = view.Units.Where(u => u.OwnerId == SimDriver.LocalPlayerId && u.Hp > 0 &&
            u.Aircraft is null && selected.Contains(u.Id) && u.QueuedOrders is { Count: > 0 }).ToArray();
        if (owners.Length == 0) return;

        // Equal sequences refer to a single shared order, even when different members are completing earlier orders.
        long[] sequences = owners.SelectMany(u => u.QueuedOrders!).Select(o => o.Sequence).Distinct().Order().ToArray();
        var numbers = new Dictionary<long, int>(sequences.Length);
        for (int i = 0; i < sequences.Length; i++) numbers.Add(sequences[i], i + 1);
        var marks = new Dictionary<(Vector2 Point, GroundOrderKind Kind), SortedSet<int>>();
        var segments = new HashSet<(Vector2 Start, Vector2 End)>();
        void AddMark(Vector2 point, GroundOrderKind kind, int number)
        {
            if (!marks.TryGetValue((point, kind), out var labels))
                marks.Add((point, kind), labels = new());
            labels.Add(number);
        }

        foreach (var owner in owners)
        {
            Vector2? previous = new Vector2(owner.Pos.X / (float)view.MilliPerTile, owner.Pos.Y / (float)view.MilliPerTile);
            GroundOrderKind activeKind = owner.TargetEntityId.HasValue ? GroundOrderKind.Attack :
                owner.AttackMoveGoal.HasValue ? GroundOrderKind.AttackMove : GroundOrderKind.Move;
            Int2? activeTile = owner.TargetEntityId.HasValue ? null : owner.AttackMoveGoal ?? owner.QueuedLineActiveMoveGoal;
            // Start at the active goal instead of falsely showing the next queued destination as the current order.
            if (owner.TargetEntityId.HasValue || activeTile.HasValue)
                AppendDestination(activeKind, Destination(view, activeTile, owner.TargetEntityId), 0);
            foreach (var order in owner.QueuedOrders!)
                AppendDestination(order.Kind, Destination(view, order.TargetTile, order.TargetEntityId), numbers[order.Sequence]);

            void AppendDestination(GroundOrderKind kind, Vector2? point, int number)
            {
                if (point is not { } p)
                {
                    // Never join a line through a hidden enemy location, or infer its position.
                    previous = null;
                    return;
                }
                AddMark(p, kind, number);
                if (previous is { } from && from.DistanceSquaredTo(p) > .01f)
                    segments.Add((from, p));
                previous = p;
            }
        }

        if (segments.Count > 0)
        {
            _queuedLineMesh.SurfaceBegin(Mesh.PrimitiveType.Triangles);
            foreach (var (start, end) in segments)
            {
                Vector2 delta = end - start;
                float length = delta.Length();
                Vector2 direction = delta / length;
                for (float distance = 0; distance < length; distance += .65f)
                    Stroke(_queuedLineMesh, start + direction * distance,
                        start + direction * Mathf.Min(length, distance + .40f), .075f);
            }
            _queuedLineMesh.SurfaceEnd();
            _queuedLine.Visible = true;
        }

        int index = 0;
        var offsets = new Dictionary<Vector2, int>();
        foreach (var entry in marks.OrderBy(m => m.Value.Min).ThenBy(m => m.Key.Point.X).ThenBy(m => m.Key.Point.Y).ThenBy(m => m.Key.Kind))
        {
            var marker = QueueMarker(index++);
            var (point, kind) = entry.Key;
            var template = kind switch { GroundOrderKind.Move => _move, GroundOrderKind.AttackMove => _attackMove, _ => _attack };
            marker.Icon.Mesh = template.Mesh;
            marker.Icon.MaterialOverride = template.MaterialOverride;
            marker.Root.Position = new Vector3(point.X, .12f, point.Y);
            marker.Number.Text = NumberText(entry.Value);
            int offset = offsets.GetValueOrDefault(point);
            offsets[point] = offset + 1;
            marker.Number.Position = new Vector3(0, .75f + offset * .65f, 0);
            marker.Root.Visible = true;
        }
    }

    private (Node3D Root, MeshInstance3D Icon, Label3D Number) QueueMarker(int index)
    {
        if (index < _queueMarkers.Count) return _queueMarkers[index];
        var root = new Node3D { Name = $"QueuedOrder{index}", Visible = false };
        var icon = new MeshInstance3D { Name = "Icon", Scale = new Vector3(.7f, 1, .7f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        var label = new Label3D { Name = "Number", Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            NoDepthTest = true, FontSize = 48, OutlineSize = 12, PixelSize = .015f,
            Modulate = new Color("#ffffff") };
        root.AddChild(icon);
        root.AddChild(label);
        AddChild(root);
        var result = (root, icon, label);
        _queueMarkers.Add(result);
        return result;
    }

    private static string NumberText(SortedSet<int> numbers)
    {
        // Repeated moves to a single tile share one marker, including a full 32-order line.
        var ranges = new List<string>();
        if (numbers.Contains(0)) ranges.Add("NOW");
        int start = -1, last = -1;
        foreach (int number in numbers)
        {
            if (number == 0) continue;
            if (start < 0) start = last = number;
            else if (number == last + 1) last = number;
            else { ranges.Add(start == last ? $"{start}" : $"{start}–{last}"); start = last = number; }
        }
        if (start >= 0) ranges.Add(start == last ? $"{start}" : $"{start}–{last}");
        return string.Join(" · ", ranges);
    }

    private static Vector2? Destination(SimSnapshot view, Int2? tile, int? target)
    {
        if (target is { } id)
        {
            var unit = view.Units.FirstOrDefault(u => u.Id == id && u.OwnerId != SimDriver.LocalPlayerId && u.Hp > 0);
            var building = view.Buildings.FirstOrDefault(b => b.Id == id && b.OwnerId != SimDriver.LocalPlayerId &&
                b.Hp > 0 && !b.IsRemembered);
            if (unit is not null)
            {
                if (!IsVisible(view, unit.Pos.ToTile(view.MilliPerTile))) return null;
                return new Vector2(unit.Pos.X / (float)view.MilliPerTile, unit.Pos.Y / (float)view.MilliPerTile);
            }
            if (building is not null && IsVisible(view, building.OriginTile))
                return new Vector2(building.OriginTile.X + building.Footprint.X * .5f, building.OriginTile.Y + building.Footprint.Y * .5f);
            return null;
        }
        // The player supplied these ground coordinates, so showing them in fog reveals no hidden entity.
        if (tile is { } t && t.X >= 0 && t.Y >= 0 && t.X < view.MapWidth && t.Y < view.MapHeight)
            return new Vector2(t.X + .5f, t.Y + .5f);
        return null;
    }

    public void Advance(double delta, SimSnapshot view)
    {
        if (view.Match.Phase == MatchPhase.Ended)
        {
            ClearOrder();
            _rallyLine.Visible = _range.Visible = false;
            return;
        }
        if (_activeOrder is null) return;
        _remaining -= (float)delta;
        if (_remaining <= 0 || !IsVisible(view, _orderTile)) ClearOrder();
    }

    private void ClearOrder()
    {
        if (_activeOrder is not null) _activeOrder.Visible = false;
        _activeOrder = null;
        _remaining = 0;
        _queuedPreviewIds = null;
    }

    public void SetRallyLine(Vector3? from, Vector3? to)
    {
        _rallyLine.Visible = false;
        if (from is not { } a || to is not { } b) return;
        Vector3 d = b - a;
        if (d.LengthSquared() < .001f) return;
        _rallyLine.Position = (a + b) * .5f + Vector3.Up * .065f;
        _rallyLine.Rotation = new Vector3(0, Mathf.Atan2(d.X, d.Z), 0);
        _rallyLine.Scale = new Vector3(1, 1, d.Length());
        _rallyLine.Visible = true;
    }

    public void SetDefenseRange(Vector3? center, Int2 footprint, float radius)
    {
        _range.Visible = false;
        if (center is not { } point || radius <= 0) return;
        var shape = (X: footprint.X * .5f, Y: footprint.Y * .5f, Radius: radius);
        if (shape != _rangeShape)
        {
            _rangeShape = shape;
            _rangeMesh.ClearSurfaces();
            _rangeMesh.SurfaceBegin(Mesh.PrimitiveType.Triangles);
            // TurretSystem measures distance from the nearest footprint edge, not from the center.
            // The exact offset outline is a rounded rectangle: four straight edges and radius arcs.
            const int arcSteps = 12;
            Vector2[] corners = [new(shape.X, shape.Y), new(-shape.X, shape.Y), new(-shape.X, -shape.Y), new(shape.X, -shape.Y)];
            Vector2? first = null, last = null;
            for (int c = 0; c < corners.Length; c++)
            {
                for (int i = 0; i <= arcSteps; i++)
                {
                    float angle = (c * .5f + i * .5f / arcSteps) * Mathf.Pi;
                    Vector2 vertex = corners[c] + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                    if (last is { } previous) Stroke(_rangeMesh, previous, vertex, .075f);
                    else first = vertex;
                    last = vertex;
                }
            }
            if (last is { } end && first is { } start) Stroke(_rangeMesh, end, start, .075f);
            _rangeMesh.SurfaceEnd();
        }
        _range.Position = point + Vector3.Up * .07f;
        _range.Visible = true;
    }
}
