using Godot;

namespace Rts.GodotApp;

/// <summary>
/// 45-degree isometric orthographic camera with arrow/WASD/edge pan, middle-mouse drag,
/// smooth cursor-centered zoom, and Space/Home snap-to-base. Also keeps the mouse inside the window (F10 toggles), so that
/// overshooting an edge does not stop the panning.
/// </summary>
public partial class OrthoCamera : Camera3D
{
    private const float BasePanSpeed = 24f;
    private const float DefaultZoom = 24f;
    private const float EdgePanMarginPx = 20f;
    private const float MaxEdgePanRatio = 0.04f;
    private const float RightEdgePanDelaySeconds = 0.25f;
    private const float SidebarWidthPx = 240f;
    private const float WindowEdgePx = 4f;
    private const float MinZoom = 10f;
    private const float MaxZoom = 48f;
    private const float ZoomStep = 3.0f;
    private const float ZoomLerpSpeed = 14f;
    private const float CameraDistance = 45f;
    private const float MapMin = 0f;

    private Vector3 _focusPoint = new(10f, 0f, 10f);
    private Vector3 _homeFocusPoint = new(10f, 0f, 10f);
    private float _targetSize = DefaultZoom;
    private Vector2 _zoomAnchorScreenPos;
    private bool _hasZoomAnchor;
    private bool _isMiddleDragging;
    private float _rightEdgeHoverTimer;
    private bool? _mouseTrapOverride;
    private SimDriver _sim = null!;

    public override void _Ready()
    {
        _sim = GetParent<SimDriver>();
        Projection = ProjectionType.Orthogonal;
        Size = DefaultZoom;
        _targetSize = DefaultZoom;
        Near = 0.1f;
        Far = 200f;
        RotationDegrees = new Vector3(-45f, 45f, 0f);
        UpdateTransform();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMWindowFocusOut)
        {
            _isMiddleDragging = false;
            _rightEdgeHoverTimer = 0f;
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }
    }

    private bool IsMouseTrapActive()
    {
        if (_mouseTrapOverride is { } explicitChoice) return explicitChoice;
        Window window = GetWindow();
        return window.Mode is Window.ModeEnum.Fullscreen or Window.ModeEnum.ExclusiveFullscreen;
    }

    /// <summary>
    /// Traps the mouse once it is inside the focused window (by default in Full Screen, or whenever toggled via F10).
    /// Trapping it on focus alone would snatch it away from a player who is moving or resizing the window by its frame.
    /// </summary>
    private void UpdateMouseTrap()
    {
        if (!IsMouseTrapActive())
        {
            if (Input.MouseMode == Input.MouseModeEnum.Confined)
            {
                Input.MouseMode = Input.MouseModeEnum.Visible;
            }
            return;
        }
        if (Input.MouseMode == Input.MouseModeEnum.Confined) return;

        Window window = GetWindow();
        if (window.HasFocus() &&
            new Rect2I(window.Position, window.Size).HasPoint(DisplayServer.MouseGetPosition()) &&
            !Input.IsMouseButtonPressed(MouseButton.Left))
        {
            Input.MouseMode = Input.MouseModeEnum.Confined;
        }
    }

    public void FocusOnWorldPosition(Vector3 worldFocus, bool setAsHome = true)
    {
        _hasZoomAnchor = false;
        _focusPoint = ClampFocus(worldFocus);
        if (setAsHome)
        {
            _homeFocusPoint = _focusPoint;
        }
        UpdateTransform();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey key && key.Pressed && !key.Echo)
        {
            if (key.Keycode == Key.L && !key.CtrlPressed && !key.AltPressed && !key.MetaPressed && !key.ShiftPressed)
            {
                if (!GetTree().Paused && _sim.AttackAlerts.Last is { } alert)
                {
                    int milli = _sim.CurrentSnapshot.MilliPerTile;
                    FocusOnWorldPosition(new Vector3(alert.Position.X / (float)milli, 0, alert.Position.Y / (float)milli), setAsHome: false);
                }
                GetViewport().SetInputAsHandled();
                return;
            }

            if ((key.Keycode == Key.Space || key.Keycode == Key.Home) &&
                !key.CtrlPressed && !key.AltPressed && !key.MetaPressed && !key.ShiftPressed)
            {
                if (GetTree().Paused) return;
                var yard = key.Keycode == Key.Home
                    ? _sim.CurrentSnapshot.Buildings.FirstOrDefault(b => b.OwnerId == SimDriver.LocalPlayerId &&
                        b.DefId == "conyard" && b.Hp > 0 && !b.IsRemembered)
                    : null;
                if (yard is not null)
                    FocusOnWorldPosition(new Vector3(yard.OriginTile.X + yard.Footprint.X / 2f,
                        0, yard.OriginTile.Y + yard.Footprint.Y / 2f), setAsHome: false);
                else
                {
                    _focusPoint = _homeFocusPoint;
                    UpdateTransform();
                }
                GetViewport().SetInputAsHandled();
                return;
            }

            if (key.Keycode == Key.F10 &&
                !key.CtrlPressed && !key.AltPressed && !key.MetaPressed && !key.ShiftPressed)
            {
                _mouseTrapOverride = !IsMouseTrapActive();
                Input.MouseMode = Input.MouseModeEnum.Visible; // UpdateMouseTrap takes it from here
                GetViewport().SetInputAsHandled();
                return;
            }
        }

        if (@event is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex == MouseButton.Middle)
            {
                _isMiddleDragging = mb.Pressed;
                if (mb.Pressed)
                {
                    GetViewport().SetInputAsHandled();
                }
                return;
            }

            if (mb.Pressed)
            {
                Vector2 viewSize = GetViewport().GetVisibleRect().Size;
                if (mb.Position.X < viewSize.X - SidebarWidthPx)
                {
                    if (mb.ButtonIndex == MouseButton.WheelUp)
                    {
                        _targetSize = Mathf.Clamp(_targetSize - ZoomStep, MinZoom, MaxZoom);
                        _zoomAnchorScreenPos = mb.Position;
                        _hasZoomAnchor = true;
                        GetViewport().SetInputAsHandled();
                    }
                    else if (mb.ButtonIndex == MouseButton.WheelDown)
                    {
                        _targetSize = Mathf.Clamp(_targetSize + ZoomStep, MinZoom, MaxZoom);
                        _zoomAnchorScreenPos = mb.Position;
                        _hasZoomAnchor = true;
                        GetViewport().SetInputAsHandled();
                    }
                }
            }
        }
        else if (@event is InputEventMouseMotion mm && _isMiddleDragging)
        {
            if (!Input.IsMouseButtonPressed(MouseButton.Middle))
            {
                _isMiddleDragging = false;
                return;
            }

            if (TryProjectScreenToGround(mm.Position - mm.Relative, out Vector3 prevGround) &&
                TryProjectScreenToGround(mm.Position, out Vector3 curGround))
            {
                _focusPoint = ClampFocus(_focusPoint + (prevGround - curGround));
                UpdateTransform();
                GetViewport().SetInputAsHandled();
            }
        }
    }

    public override void _Process(double delta)
    {
        UpdateMouseTrap();

        float dt = (float)delta;
        bool transformDirty = false;

        if (!Mathf.IsEqualApprox(Size, _targetSize))
        {
            Vector3 anchorWorldBefore = Vector3.Zero;
            bool anchorValid = _hasZoomAnchor && TryProjectScreenToGround(_zoomAnchorScreenPos, out anchorWorldBefore);

            float t = 1f - Mathf.Exp(-ZoomLerpSpeed * dt);
            Size = Mathf.Abs(_targetSize - Size) < 0.01f
                ? _targetSize
                : Mathf.Lerp(Size, _targetSize, t);

            if (anchorValid && TryProjectScreenToGround(_zoomAnchorScreenPos, out Vector3 anchorWorldAfter))
            {
                _focusPoint = ClampFocus(_focusPoint + (anchorWorldBefore - anchorWorldAfter));
            }

            if (Mathf.IsEqualApprox(Size, _targetSize))
            {
                _hasZoomAnchor = false;
            }

            transformDirty = true;
        }

        if (!GetWindow().HasFocus())
        {
            _isMiddleDragging = false;
            _rightEdgeHoverTimer = 0f;
            if (transformDirty) UpdateTransform();
            return;
        }

        Vector2 input = Vector2.Zero;

        // With units selected, A and S are orders (see BoxSelector), so the letter keys stop panning.
        bool lettersPan = _sim.SelectedUnitIds.Count == 0;
        if ((lettersPan && Input.IsKeyPressed(Key.W)) || Input.IsKeyPressed(Key.Up)) input.Y += 1f;
        if ((lettersPan && Input.IsKeyPressed(Key.S)) || Input.IsKeyPressed(Key.Down)) input.Y -= 1f;
        if ((lettersPan && Input.IsKeyPressed(Key.D)) || Input.IsKeyPressed(Key.Right)) input.X += 1f;
        if ((lettersPan && Input.IsKeyPressed(Key.A)) || Input.IsKeyPressed(Key.Left)) input.X -= 1f;

        Viewport viewport = GetViewport();
        Vector2 viewSize = viewport.GetVisibleRect().Size;
        Vector2 mouse = viewport.GetMousePosition();
        float playWidth = Mathf.Max(1f, viewSize.X - SidebarWidthPx);

        // Over the sidebar the map rests, except in two cases that mean the player is reaching for the right edge: dragging a
        // selection box there, or pushing a trapped mouse against the window border.
        bool isAtWindowEdge = Input.MouseMode == Input.MouseModeEnum.Confined && mouse.X >= viewSize.X - WindowEdgePx;
        if (_sim.IsBoxSelecting)
        {
            mouse = mouse.Clamp(Vector2.Zero, new Vector2(playWidth - 1f, viewSize.Y));
        }
        else if (isAtWindowEdge)
        {
            mouse.X = playWidth - 1f;
        }

        // Pan only when the cursor reaches the narrow screen-edge strip (never across the inner playfield).
        if (!_isMiddleDragging &&
            mouse.X >= 0f && mouse.X < playWidth &&
            mouse.Y >= 0f && mouse.Y <= viewSize.Y)
        {
            float marginX = Mathf.Min(EdgePanMarginPx, playWidth * MaxEdgePanRatio);
            float marginY = Mathf.Min(EdgePanMarginPx, viewSize.Y * MaxEdgePanRatio);

            if (mouse.X < marginX)
            {
                input.X -= 1f;
                _rightEdgeHoverTimer = 0f;
            }
            else if (mouse.X > playWidth - marginX)
            {
                _rightEdgeHoverTimer += dt;
                if (_rightEdgeHoverTimer >= RightEdgePanDelaySeconds)
                {
                    input.X += 1f;
                }
            }
            else
            {
                _rightEdgeHoverTimer = 0f;
            }

            if (mouse.Y < marginY) input.Y += 1f;
            else if (mouse.Y > viewSize.Y - marginY) input.Y -= 1f;
        }
        else
        {
            _rightEdgeHoverTimer = 0f;
        }

        if (input.LengthSquared() > 0f)
        {
            input = input.Normalized();
            Vector3 forward = -GlobalTransform.Basis.Z;
            forward.Y = 0f;
            forward = forward.Normalized();

            Vector3 right = GlobalTransform.Basis.X;
            right.Y = 0f;
            right = right.Normalized();

            float zoomScaledSpeed = BasePanSpeed * (Size / DefaultZoom);
            Vector3 move = (right * input.X + forward * input.Y) * zoomScaledSpeed * dt;
            _focusPoint = ClampFocus(_focusPoint + move);
            transformDirty = true;
        }

        if (transformDirty)
        {
            UpdateTransform();
        }
    }

    private Vector3 ClampFocus(Vector3 pos)
    {
        return new Vector3(
            Mathf.Clamp(pos.X, MapMin, _sim.CurrentSnapshot.MapWidth),
            0f,
            Mathf.Clamp(pos.Z, MapMin, _sim.CurrentSnapshot.MapHeight));
    }

    internal bool TryGetGroundViewCorners(Vector3[] corners)
    {
        if (corners.Length < 4 || GetViewport() is not { } viewport) return false;
        Vector2 viewSize = viewport.GetVisibleRect().Size;
        float playWidth = Mathf.Max(1f, viewSize.X - SidebarWidthPx);
        if (viewSize.Y <= 1f) return false;
        return TryProjectScreenToGround(new Vector2(0f, 0f), out corners[0]) &&
               TryProjectScreenToGround(new Vector2(playWidth, 0f), out corners[1]) &&
               TryProjectScreenToGround(new Vector2(playWidth, viewSize.Y), out corners[2]) &&
               TryProjectScreenToGround(new Vector2(0f, viewSize.Y), out corners[3]);
    }

    private bool TryProjectScreenToGround(Vector2 screenPos, out Vector3 groundPos)
    {
        Vector3 origin = ProjectRayOrigin(screenPos);
        Vector3 normal = ProjectRayNormal(screenPos);
        if (Mathf.Abs(normal.Y) < 0.0001f)
        {
            groundPos = Vector3.Zero;
            return false;
        }

        float t = -origin.Y / normal.Y;
        groundPos = origin + normal * t;
        groundPos.Y = 0f;
        return true;
    }

    private void UpdateTransform()
    {
        Vector3 forward = -Basis.Z;
        GlobalPosition = _focusPoint - forward * CameraDistance;
    }
}
