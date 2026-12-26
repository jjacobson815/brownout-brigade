using Godot;
using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>
/// The visible side of one unit: model, turret, recoil, banking, engine effects, health bar and bomb pips. Everything it shows
/// comes from snapshots; smoothing between ticks happens here.
/// </summary>
public sealed class UnitView
{
    private const float HullTurnSpeed = 7.5f;
    private const float SoldierTurnSpeed = 14f;
    private const float RecoilDistance = 0.11f;
    private const float RecoilSeconds = 0.42f;
    private const float RockAngle = 0.075f;
    private const float PadHeight = 0.09f;
    private const float RingHeight = 0.03f;
    private const float GroundTurnSpeed = 2.6f;
    private const float ExhaustSeconds = 1f / 60f;
    private const float DownwashSeconds = 1f / 30f;
    private const float ContrailSpacing = 0.18f;
    private const float GearAltitude = 0.7f;

    private static readonly Color FullPip = new(1f, 0.78f, 0.2f);
    private static readonly Color EmptyPip = new(0.16f, 0.16f, 0.18f);

    private readonly Node3D? _turret;
    private readonly Node3D? _barrel;
    private readonly Vector3 _barrelRest;
    private readonly Node3D[] _muzzles;
    private readonly Node3D[] _exhausts;
    private readonly Node3D[] _wingTips;
    private readonly Node3D? _cargo;
    private readonly Node3D? _bombs;
    private readonly Node3D? _gear;
    private readonly MeshInstance3D _selectionRing;
    private readonly MeshInstance3D _hpFill;
    private readonly List<StandardMaterial3D> _pips = new();
    private readonly string _category;
    private float _lastHpRatio = -1f;
    private bool _lastHighContrast;
    private int _lastCargo = -1;
    private int _lastAmmo = -1;
    private bool _lastSelected;

    private float _yaw;
    private float _aimYaw;
    private float _bank;
    private float _pitch;
    private float _recoil;
    private float _rock;
    private float _effectTimer;
    private float _exhaustTimer;
    private float _downwashTimer;
    private readonly Vector3[] _lastTips;
    private bool _isPlaced;

    public Node3D Root { get; }
    public Node3D Model { get; }

    /// <summary>Movement in world units during the latest tick.</summary>
    public Vector3 MovePerTick { get; private set; }

    public Vector3 AimDirection => new(Mathf.Sin(_aimYaw), 0f, Mathf.Cos(_aimYaw));

    public UnitView(UnitSnapshot unit, UnitDef def, PackedScene scene, Color teamColor)
    {
        _category = def.Category;
        Root = scene.Instantiate<Node3D>();
        _selectionRing = Root.GetNode<MeshInstance3D>("SelectionRing");
        _hpFill = Root.GetNode<MeshInstance3D>("Bars/HpFill");
        Model = ModelLibrary.Instantiate(unit.DefId, teamColor);
        Root.AddChild(Model);

        _turret = ModelLibrary.Find(Model, "Turret");
        _barrel = ModelLibrary.Find(Model, "Barrel");
        _barrelRest = _barrel?.Position ?? Vector3.Zero;
        _muzzles = ModelLibrary.FindAll(Model, "Muzzle");
        _exhausts = ModelLibrary.FindAll(Model, "Exhaust");
        _wingTips = new[] { "WingL", "WingR" }.Select(n => ModelLibrary.Find(Model, n)).OfType<Node3D>().ToArray();
        _lastTips = new Vector3[_wingTips.Length];
        _cargo = ModelLibrary.Find(Model, "Cargo");
        _bombs = ModelLibrary.Find(Model, "Bombs");
        _gear = ModelLibrary.Find(Model, "Gear");

        if (_category == UnitCategories.Infantry)
        {
            _selectionRing.Scale = new Vector3(0.55f, 1f, 0.55f);
            Model.Scale = Vector3.One * 1.35f; // true to scale, soldiers are too small to read
            // Soldiers are tiny sub-pixel shadow casters when zoomed out; skipping their shadow pass saves draw calls.
            foreach (var part in ModelLibrary.Meshes(Model))
            {
                part.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            }
        }
        else
        {
            float ring = Mathf.Max(1f, def.RadiusMilli / 380f);
            _selectionRing.Scale = new Vector3(ring, 1f, ring);
            if (_barrel is MeshInstance3D barrelMesh)
            {
                barrelMesh.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            }
        }

        _hpFill.MaterialOverride = HealthBar.CreateFillMaterial();
        if (unit.Aircraft is { } aircraft)
        {
            CreatePips(aircraft.MaxAmmo);
        }
    }

    private void CreatePips(int count)
    {
        const float spacing = 0.2f;
        for (int i = 0; i < count; i++)
        {
            var material = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
            _pips.Add(material);
            Root.GetNode("Bars").AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(0.15f, 0.07f, 0.07f) },
                MaterialOverride = material,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Position = new Vector3((i - (count - 1) * 0.5f) * spacing, 0.9f, 0f)
            });
        }
    }

    /// <summary>Places the unit for this frame, <paramref name="alpha"/> of the way from the previous tick to the latest.</summary>
    public void Update(UnitSnapshot u, float milliPerTile, float alpha, float delta, bool isSelected, BattleEffects effects, bool highContrastHealth = false)
    {
        Vector3 prev = Position(u.PrevPos, u.PrevAltitudeMilli, milliPerTile);
        Vector3 current = Position(u.Pos, u.AltitudeMilli, milliPerTile);
        Root.Position = prev.Lerp(current, alpha);
        Vector3 perTick = current - prev;
        MovePerTick = perTick;

        float hullYaw = Mathf.LerpAngle(Yaw(u.PrevHeading), Yaw(u.Heading), alpha);
        float aimYaw = u.PrevAimHeading is { } prevAim && u.AimHeading is { } aim
            ? Mathf.LerpAngle(Yaw(prevAim), Yaw(aim), _category == UnitCategories.Infantry ? 1f : alpha)
            : hullYaw;
        if (!_isPlaced)
        {
            _isPlaced = true;
            _yaw = _category == UnitCategories.Infantry ? aimYaw : hullYaw;
        }

        _recoil = Mathf.Max(0f, _recoil - delta / RecoilSeconds);
        _rock = Mathf.Max(0f, _rock - delta / 0.3f);
        _aimYaw = aimYaw;

        if (_category == UnitCategories.Aircraft)
        {
            FlyModel(u, hullYaw, perTick, milliPerTile, delta, effects);
        }
        else
        {
            DriveModel(hullYaw, aimYaw, delta);
            EmitGroundEffects(u, perTick, delta, effects);
        }

        if (_lastSelected != isSelected)
        {
            _lastSelected = isSelected;
            _selectionRing.Visible = isSelected;
        }
        if (_cargo is not null && u.CarryCapacity > 0 && _lastCargo != u.Cargo)
        {
            _lastCargo = u.Cargo;
            float fill = (float)u.Cargo / u.CarryCapacity;
            _cargo.Visible = u.Cargo > 0;
            _cargo.Scale = new Vector3(1f, 0.25f + fill * 0.75f, 1f);
        }
        float hpRatio = u.MaxHp > 0 ? (float)u.Hp / u.MaxHp : 1f;
        if (_lastHpRatio != hpRatio || _lastHighContrast != highContrastHealth)
        {
            _lastHpRatio = hpRatio;
            _lastHighContrast = highContrastHealth;
            HealthBar.Update(_hpFill, hpRatio, 0.85f, highContrastHealth);
        }
        if (_pips.Count > 0)
        {
            int ammo = u.Aircraft?.Ammo ?? 0;
            if (_lastAmmo != ammo)
            {
                _lastAmmo = ammo;
                for (int i = 0; i < _pips.Count; i++)
                {
                    _pips[i].AlbedoColor = i < ammo ? FullPip : EmptyPip;
                }
            }
        }
    }

    public void ApplyTeamPalette(UnitSnapshot unit, Color color, bool highContrastHealth)
    {
        ModelLibrary.ApplyTeamColor(Model, color);
        float hpRatio = unit.MaxHp > 0 ? (float)unit.Hp / unit.MaxHp : 1f;
        _lastHpRatio = hpRatio;
        _lastHighContrast = highContrastHealth;
        HealthBar.Update(_hpFill, hpRatio, .85f, highContrastHealth);
    }

    /// <summary>Kicks the gun back and rocks the hull. Returns where the shots leave from.</summary>
    public IReadOnlyList<Vector3> Fire(Heading? aim)
    {
        _recoil = 1f;
        _rock = 1f;
        _aimYaw = aim is { } heading ? Yaw(heading) : _aimYaw;
        if (_category == UnitCategories.Infantry)
        {
            // Soldiers fire the moment they pick a target, so face it now rather than shoot sideways.
            _yaw = _aimYaw;
            Model.Rotation = new Vector3(0f, _yaw, 0f);
        }
        return _muzzles.Length > 0
            ? _muzzles.Select(m => m.GlobalPosition).ToArray()
            : [Root.GlobalPosition + AimDirection * 0.4f + Vector3.Up * 0.52f];
    }

    private void DriveModel(float hullYaw, float aimYaw, float delta)
    {
        bool isSoldier = _category == UnitCategories.Infantry;
        _yaw = Mathf.RotateToward(_yaw, isSoldier ? aimYaw : hullYaw, (isSoldier ? SoldierTurnSpeed : HullTurnSpeed) * delta);

        // The hull leans away from its own shot, whichever way the turret points.
        float side = aimYaw - _yaw;
        float lean = _turret is null ? 0f : RockAngle * _rock * _rock;
        Model.Rotation = new Vector3(-lean * Mathf.Cos(side), _yaw, lean * Mathf.Sin(side));

        if (_turret is not null)
        {
            _turret.Rotation = new Vector3(0f, side, 0f);
        }
        if (_barrel is not null)
        {
            // Out in an instant, back slowly.
            _barrel.Position = _barrelRest + new Vector3(0f, 0f, -RecoilDistance * Mathf.SmoothStep(0f, 1f, _recoil));
        }
    }

    private void EmitGroundEffects(UnitSnapshot u, Vector3 perTick, float delta, BattleEffects effects)
    {
        if (_category != UnitCategories.Vehicle) return;

        _effectTimer -= delta;
        if (_effectTimer > 0f) return;
        _effectTimer = 0.09f;

        bool isMoving = perTick.LengthSquared() > 0.0004f;
        Vector3 back = -Model.GlobalBasis.Z.Normalized();
        foreach (var exhaust in _exhausts)
        {
            if (isMoving || GD.Randf() < 0.25f)
            {
                effects.TankExhaust(exhaust.GlobalPosition, back, isMoving);
            }
        }
        if (isMoving)
        {
            Vector3 side = Model.GlobalBasis.X.Normalized() * 0.28f;
            effects.TrackDust(Root.GlobalPosition + back * 0.42f + side, back);
            effects.TrackDust(Root.GlobalPosition + back * 0.42f - side, back);
        }
        if (u.Hp * 2 < u.MaxHp)
        {
            effects.DamageSmoke(Root.GlobalPosition + Vector3.Up * 0.42f + back * 0.2f, 0.25f, burning: u.Hp * 4 < u.MaxHp);
        }
    }

    private void FlyModel(
        UnitSnapshot u, float hullYaw, Vector3 perTick, float milliPerTile, float delta, BattleEffects effects)
    {
        float altitude = Root.Position.Y;
        bool isAirborne = altitude > 0.01f;
        float forwardSpeed = new Vector2(perTick.X, perTick.Z).Length();
        float turn = Mathf.AngleDifference(Yaw(u.PrevHeading), Yaw(u.Heading));

        // Bank into turns at speed, raise the nose to climb and to brake into a hover.
        float wantedBank = isAirborne ? Mathf.Clamp(-turn * 9f * Mathf.Clamp(forwardSpeed / 0.2f, 0f, 1f), -1.05f, 1.05f) : 0f;
        float wantedPitch = isAirborne ? Mathf.Clamp(-perTick.Y * 3.2f, -0.45f, 0.35f) : 0f;
        float blend = 1f - Mathf.Exp(-7f * delta);
        _bank = Mathf.Lerp(_bank, wantedBank, blend);
        _pitch = Mathf.Lerp(_pitch, wantedPitch, blend);
        // Touching down turns a jet to face the front of the pad at once. Let it finish that turn on the ground.
        _yaw = u.AltitudeMilli > 0 ? hullYaw : Mathf.RotateToward(_yaw, hullYaw, GroundTurnSpeed * delta);
        Model.Rotation = new Vector3(_pitch, _yaw, _bank);
        Model.Position = new Vector3(0f, PadHeight * Mathf.Clamp(1f - altitude / 0.5f, 0f, 1f), 0f);
        _selectionRing.Position = Model.Position + Vector3.Up * RingHeight;

        if (_gear is not null) _gear.Visible = altitude < GearAltitude;
        if (_bombs is not null) _bombs.Visible = u.Aircraft is not { Ammo: 0 };
        if (!isAirborne) return;

        Vector3 back = -Model.GlobalBasis.Z.Normalized();
        float thrust = Mathf.Clamp(0.35f + forwardSpeed / 0.3f * 0.65f, 0f, 1f);
        if (IsDue(ref _exhaustTimer, ExhaustSeconds, delta))
        {
            foreach (var exhaust in _exhausts)
            {
                effects.JetExhaust(exhaust.GlobalPosition, back, thrust);
            }
        }
        if (altitude < 1.4f && IsDue(ref _downwashTimer, DownwashSeconds, delta))
        {
            effects.Downwash(Root.GlobalPosition with { Y = 0f });
        }

        for (int i = 0; i < _wingTips.Length; i++)
        {
            Vector3 tip = _wingTips[i].GlobalPosition;
            if (forwardSpeed <= 0.2f)
            {
                _lastTips[i] = tip;
            }
            else if (tip.DistanceTo(_lastTips[i]) >= ContrailSpacing)
            {
                effects.Contrail(_lastTips[i], tip, Mathf.Min(1f, 0.3f + Mathf.Abs(_bank)));
                _lastTips[i] = tip;
            }
        }
        _effectTimer -= delta;
        if (_effectTimer <= 0f && u.Hp * 2 < u.MaxHp)
        {
            _effectTimer = 0.035f;
            effects.DamageSmoke(Root.GlobalPosition + back * 0.4f, 0.15f, burning: u.Hp * 4 < u.MaxHp);
        }
    }

    /// <summary>Paces an effect by time instead of by frame, so it looks the same at any frame rate.</summary>
    private static bool IsDue(ref float timer, float interval, float delta)
    {
        timer -= delta;
        if (timer > 0f) return false;
        timer = Mathf.Max(0f, timer + interval);
        return true;
    }

    public static float Yaw(Heading heading) => Mathf.Atan2(heading.X, heading.Y);

    private static Vector3 Position(MilliPos pos, int altitudeMilli, float milliPerTile) =>
        new(pos.X / milliPerTile, altitudeMilli / milliPerTile, pos.Y / milliPerTile);
}
