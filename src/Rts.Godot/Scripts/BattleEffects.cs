using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Vision;

namespace Rts.GodotApp;

/// <summary>
/// Every visual effect of a battle: muzzle flashes, projectiles, impacts, explosions, smoke, scorch marks and wrecks.
/// Purely cosmetic; it is told what happened and never talks to the simulation.
/// </summary>
public partial class BattleEffects : Node3D
{
    private const int MaxFlashLights = 10;
    private const int MaxTracks = 320;
    private const int MaxDust = 240;
    private const float TrackSeconds = 8f;
    private const float FallingSmokeSeconds = 1f / 60f;
    private const float RocketSmokeSpacing = 0.1f;
    private const float AbyssDepth = 15f;
    private const float WreckSeconds = 14f;
    private const float WreckSinkSeconds = 3f;
    private const int MaxVehicleWrecks = 48;
    private const int MaxBuildingRemains = 24;
    private const int MaxBodies = 48;

    private static readonly Color FireCore = new(2.3f, 1.55f, 0.6f);
    private static readonly Color FireBody = new(1.7f, 0.66f, 0.13f);
    private static readonly Color FireEnd = new(0.28f, 0.05f, 0.015f, 0f);

    private sealed class FlashLight
    {
        public required OmniLight3D Node { get; init; }
        public float Energy { get; set; }
        public float Age { get; set; }
        public float Life { get; set; }
        public bool IsShown { get; set; }
    }

    private sealed class Rocket
    {
        public required Node3D Node { get; init; }
        public required Vector3 From { get; init; }
        public required Func<Vector3> Target { get; init; }
        public required Action<Vector3> OnHit { get; init; }
        public required float Duration { get; init; }
        public float Age { get; set; }
        public Vector3 SmokedTo { get; set; }
    }

    private sealed class Wreck
    {
        public required Node3D Root { get; init; }
        public required float Life { get; init; }
        public float Size { get; init; } = 1f;
        public float Age { get; set; }
        public float SmokeTimer { get; set; }
        public StandardMaterial3D? FadeMaterial { get; set; }

        /// <summary>A turret thrown off by the blast, spinning until it lands.</summary>
        public Node3D? Loose { get; init; }
        public Vector3 LooseVelocity { get; set; }
        public Vector3 LooseSpin { get; set; }
        public float LooseRestHeight { get; init; }
    }

    private sealed class Remains
    {
        public required Node3D Root { get; init; }
        public required Tween Tween { get; init; }
        public required float Life { get; init; }
        public Vector3? SmokeOrigin { get; init; }
        public float Age { get; set; }
        public float SmokeTimer { get; set; } = 0.8f;
        public StandardMaterial3D? FadeMaterial { get; set; }
    }

    private sealed class FallingJet
    {
        public required Node3D Root { get; init; }
        public required Vector3 Velocity { get; set; }
        public required float SpinRate { get; init; }
        public required float Roll { get; set; }
        public required float Pitch { get; set; }
        public required float Yaw { get; init; }
        public float SmokeTimer { get; set; }

        /// <summary>It missed the ground past the edge of the map, and stays lost even if it drifts back under it.</summary>
        public bool IsLost { get; set; }
    }

    private readonly Random _random = new(1);
    private readonly List<(float Time, Action Run)> _scheduled = new();
    private readonly List<FlashLight> _lights = new();
    private readonly List<Rocket> _rockets = new();
    private readonly List<Wreck> _wrecks = new();
    private readonly List<Remains> _buildingRemains = new();
    private readonly List<Remains> _bodies = new();
    private readonly List<FallingJet> _fallingJets = new();

    private ParticleLayer _scorch = null!;
    private ParticleLayer _pocks = null!;
    private ParticleLayer _tracks = null!;
    private ParticleLayer _dust = null!;
    private ParticleLayer _rings = null!;
    private ParticleLayer _smoke = null!;
    private ParticleLayer _fire = null!;
    private ParticleLayer _streaks = null!;
    private ParticleLayer _trails = null!;
    private ParticleLayer _chunks = null!;
    private (ParticleLayer Layer, bool Aftermath)[] _layers = [];
    private readonly List<ShaderMaterial> _lutMaterials = new();
    private Image? _smokeLutImage;
    private ImageTexture? _smokeLutTex;
    private Image? _fireLutImage;
    private ImageTexture? _fireLutTex;
    private Camera3D _camera = null!;
    private Rect2 _mapArea;
    private StandardMaterial3D _burnt = null!;
    private StandardMaterial3D _rocketMaterial = null!;
    private CylinderMesh _rocketMesh = null!;
    private float _time;
    private float _shake;
    private VisibilitySnapshot? _visibility;
    public bool ReducedEffects { get; private set; }

    public void SetReducedEffects(bool enabled)
    {
        ReducedEffects = enabled;
        if (!enabled) return;
        _tracks.Clear();
        _dust.Clear();
        foreach (var light in _lights)
        {
            light.Age = light.Life;
            light.Node.Visible = false;
            light.Node.LightEnergy = 0f;
        }
        _shake = 0f;
        _camera.HOffset = _camera.VOffset = 0f;
    }

    public void Initialize(Camera3D camera, Vector2 mapSize)
    {
        _camera = camera;
        _mapArea = new Rect2(Vector2.Zero, mapSize);

        (_smokeLutImage, _smokeLutTex) = BuildPuffLut(isFire: false);
        (_fireLutImage, _fireLutTex) = BuildPuffLut(isFire: true);

        var scorchMaterial = LoadPuffShader("smoke", _smokeLutTex);
        scorchMaterial.SetShaderParameter("lighting", 0f);
        scorchMaterial.SetShaderParameter("map_size", mapSize);
        scorchMaterial.RenderPriority = -128; // under the fog

        AddLayer(_scorch = new ParticleLayer("Scorch", ParticleShape.Ground, scorchMaterial, 240));
        // Shell hits get a layer of their own, or a busy fight would push out the marks of the big explosions.
        AddLayer(_pocks = new ParticleLayer("Pocks", ParticleShape.Ground, scorchMaterial, 400));
        AddLayer(_tracks = new ParticleLayer("Tracks", ParticleShape.Ground, scorchMaterial, MaxTracks));
        AddLayer(_dust = new ParticleLayer("VehicleDust", ParticleShape.Billboard, LoadPuffShader("smoke", _smokeLutTex), MaxDust));
        AddLayer(_rings = new ParticleLayer("Rings", ParticleShape.Ground, LoadShader("ring"), 48));
        AddLayer(_smoke = new ParticleLayer("Smoke", ParticleShape.Billboard, LoadPuffShader("smoke", _smokeLutTex), 1400));
        AddLayer(_fire = new ParticleLayer("Fire", ParticleShape.Billboard, LoadPuffShader("fire", _fireLutTex), 1400));
        AddLayer(_streaks = new ParticleLayer("Streaks", ParticleShape.Streak, LoadShader("streak"), 700));
        AddLayer(_trails = new ParticleLayer("Trails", ParticleShape.Streak, LoadShader("trail"), 1400));
        AddLayer(_chunks = new ParticleLayer("Chunks", ParticleShape.Chunk, new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            Roughness = 0.9f
        }, 500) { Ground = _mapArea });
        // Fire on top of the smoke it makes.
        _fire.MaterialOverride.RenderPriority = 2;
        _streaks.MaterialOverride.RenderPriority = 2;

        _layers =
        [
            (_scorch, true),
            (_pocks, true),
            (_tracks, true),
            (_dust, true),
            (_rings, false),
            (_smoke, true),
            (_fire, true),
            (_streaks, false),
            (_trails, false),
            (_chunks, true)
        ];

        _burnt = new StandardMaterial3D { AlbedoColor = new Color(0.075f, 0.065f, 0.06f), Roughness = 1f };
        _rocketMaterial = new StandardMaterial3D { AlbedoColor = new Color(0.75f, 0.76f, 0.72f) };
        _rocketMesh = new CylinderMesh { TopRadius = 0.0f, BottomRadius = 0.045f, Height = 0.3f, RadialSegments = 6 };
    }

    public override void _ExitTree()
    {
        foreach (var mat in _lutMaterials)
        {
            if (GodotObject.IsInstanceValid(mat))
            {
                mat.SetShaderParameter("puff_lut", default);
                mat.SetShaderParameter("use_lut", false);
            }
        }
        _lutMaterials.Clear();
        _smokeLutTex?.Dispose();
        _smokeLutImage?.Dispose();
        _fireLutTex?.Dispose();
        _fireLutImage?.Dispose();
        _smokeLutTex = null;
        _smokeLutImage = null;
        _fireLutTex = null;
        _fireLutImage = null;
    }

    private ShaderMaterial LoadPuffShader(string name, ImageTexture lut)
    {
        var mat = LoadShader(name);
        mat.SetShaderParameter("puff_lut", lut);
        mat.SetShaderParameter("use_lut", true);
        _lutMaterials.Add(mat);
        return mat;
    }

    private static (Image Image, ImageTexture Texture) BuildPuffLut(bool isFire)
    {
        const int size = 128;
        var bytes = new byte[size * size * 2];
        for (int y = 0; y < size; y++)
        {
            float py = ((y + 0.5f) / size) * 2f - 1f;
            for (int x = 0; x < size; x++)
            {
                float px = ((x + 0.5f) / size) * 2f - 1f;
                float len = Mathf.Sqrt(px * px + py * py);
                float r, g;
                if (isFire)
                {
                    float lump = Fbm(px * 2.4f + 7f, py * 2.4f + 7f);
                    float edge = len + (lump - 0.5f) * 0.95f;
                    r = Smoothstep(0.92f, 0.3f, edge);
                    g = Smoothstep(0.75f, 0.1f, edge + (lump - 0.5f) * 0.5f);
                }
                else
                {
                    float edge = len + (Fbm(px * 1.9f + 3f, py * 1.9f + 3f) - 0.5f) * 0.9f;
                    g = Fbm(px * 2.6f + 11f, py * 2.6f + 11f);
                    r = Smoothstep(0.95f, 0.25f, edge);
                }
                int idx = (y * size + x) * 2;
                bytes[idx] = (byte)(Mathf.Clamp(r, 0f, 1f) * 255f);
                bytes[idx + 1] = (byte)(Mathf.Clamp(g, 0f, 1f) * 255f);
            }
        }
        var img = Image.CreateFromData(size, size, false, Image.Format.Rg8, bytes);
        var tex = ImageTexture.CreateFromImage(img);
        return (img, tex);
    }

    private static float Hash21(float px, float py)
    {
        px = px * 123.34f - Mathf.Floor(px * 123.34f);
        py = py * 456.21f - Mathf.Floor(py * 456.21f);
        float d = px * (px + 45.32f) + py * (py + 45.32f);
        px += d;
        py += d;
        float prod = px * py;
        return prod - Mathf.Floor(prod);
    }

    private static float ValueNoise(float px, float py)
    {
        float cx = Mathf.Floor(px);
        float cy = Mathf.Floor(py);
        float fx = px - cx;
        float fy = py - cy;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        float a = Mathf.Lerp(Hash21(cx, cy), Hash21(cx + 1f, cy), fx);
        float b = Mathf.Lerp(Hash21(cx, cy + 1f), Hash21(cx + 1f, cy + 1f), fx);
        return Mathf.Lerp(a, b, fy);
    }

    private static float Fbm(float px, float py) =>
        ValueNoise(px, py) * 0.55f +
        ValueNoise(px * 2.1f + 3.7f, py * 2.1f + 3.7f) * 0.3f +
        ValueNoise(px * 4.3f + 9.1f, py * 4.3f + 9.1f) * 0.15f;

    private static float Smoothstep(float edge0, float edge1, float x)
    {
        float t = Mathf.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private void AddLayer(ParticleLayer layer) => AddChild(layer);

    private static ShaderMaterial LoadShader(string name) => new() { Shader = GD.Load<Shader>($"res://Shaders/{name}.gdshader") };

    /// <summary>Only local-view visibility can authorize drawing persistent effects.</summary>
    public void SetViewerSnapshot(SimSnapshot view) =>
        _visibility = view.ViewerPlayerId == SimDriver.LocalPlayerId ? view.Visibility : null;

    private bool CanShowAt(Vector3 point) => _visibility?.GetState(
        new Int2(Mathf.FloorToInt(point.X), Mathf.FloorToInt(point.Z))) == VisibilityState.Visible;

    public void Advance(float delta)
    {
        _time += delta;
        for (int i = 0; i < _scheduled.Count; i++)
        {
            if (_scheduled[i].Time > _time) continue;
            Action run = _scheduled[i].Run;
            _scheduled.RemoveAt(i--);
            run();
        }

        AdvanceRockets(delta);
        AdvanceFallingJets(delta);
        AdvanceWrecks(delta);
        AdvanceRemains(_buildingRemains, delta);
        AdvanceRemains(_bodies, delta);
        AdvanceLights(delta);

        Basis cameraBasis = _camera.GlobalBasis;
        for (int i = 0; i < _layers.Length; i++)
        {
            var (layer, aftermath) = _layers[i];
            layer.Advance(delta, cameraBasis, aftermath, aftermath ? _visibility : null);
        }

        _shake = Mathf.Max(0f, _shake - delta * 1.6f);
        float amount = _shake * _shake * 0.5f;
        _camera.HOffset = amount * Mathf.Sin(_time * 71f);
        _camera.VOffset = amount * Mathf.Sin(_time * 57f + 1f);
    }

    // --- Weapons -----------------------------------------------------------

    /// <summary>A tank gun: flash, blast smoke, a tracer round, and dirt or sparks where it hits.</summary>
    public void FireShell(Vector3 muzzle, Vector3 target, float power)
    {
        MuzzleFlash(muzzle, target, 0.42f * power);
        float seconds = Mathf.Clamp(muzzle.DistanceTo(target) / 38f, 0.04f, 0.2f);
        Tracer(muzzle, target, seconds, 0.13f * power, 1.1f, new Color(3f, 2.1f, 0.9f));
        Schedule(seconds, () => ShellImpact(target, power));
    }

    /// <summary>Rifles and machine guns: a quick burst of thin tracers.</summary>
    public void FireBullets(Vector3 muzzle, Vector3 target)
    {
        for (int i = 0; i < 3; i++)
        {
            Vector3 end = target + Scatter(0.16f);
            Schedule(i * 0.055f, () =>
            {
                Puff(_fire, muzzle, Vector3.Zero, 0.05f, 0.22f, 0.3f, FireCore, FireEnd);
                Flash(muzzle, new Color(1f, 0.78f, 0.48f), 0.85f, 1.7f, 0.06f);
                Tracer(muzzle, end, Mathf.Clamp(muzzle.DistanceTo(end) / 45f, 0.03f, 0.14f), 0.045f, 0.5f, new Color(2.6f, 2.1f, 1f));
                Sparks(end, 2, 2.2f, 0.18f);
                Puff(_smoke, end, Vector3.Up * 0.4f, 0.3f, 0.1f, 0.3f, new Color(0.5f, 0.45f, 0.36f, 0.4f), new Color(0.5f, 0.45f, 0.36f, 0f));
            });
        }
    }

    /// <summary>A rocket that follows its target, trailing smoke.</summary>
    public void FireRocket(Vector3 muzzle, Func<Vector3> target)
    {
        Vector3 aim = target();
        MuzzleFlash(muzzle, aim, 0.26f);
        // Backblast
        Vector3 back = (muzzle - aim).Normalized();
        for (int i = 0; i < 4; i++)
        {
            Puff(_smoke, muzzle + back * 0.3f, back * Range(0.8f, 2f) + Scatter(0.3f), 0.5f, 0.12f, 0.45f,
                new Color(0.7f, 0.7f, 0.68f, 0.5f), new Color(0.7f, 0.7f, 0.68f, 0f), drag: 3f);
        }

        var node = new MeshInstance3D
        {
            Mesh = _rocketMesh,
            MaterialOverride = _rocketMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = muzzle
        };
        AddChild(node);
        _rockets.Add(new Rocket
        {
            Node = node,
            From = muzzle,
            SmokedTo = muzzle,
            Target = target,
            Duration = Mathf.Clamp(muzzle.DistanceTo(aim) / 13f, 0.15f, 0.7f),
            OnHit = pos => SmallExplosion(pos, 0.55f)
        });
    }

    /// <summary>Anti-air cannon: tracers climbing to the target and bursts of black smoke around it.</summary>
    public void FireFlak(Vector3 muzzle, Func<Vector3> target)
    {
        Vector3 aim = target();
        MuzzleFlash(muzzle, aim, 0.22f);
        float seconds = Mathf.Clamp(muzzle.DistanceTo(aim) / 40f, 0.05f, 0.22f);
        Tracer(muzzle + Scatter(0.08f), aim + Scatter(0.3f), seconds, 0.07f, 0.8f, new Color(3f, 1.5f, 0.6f));
        Tracer(muzzle + Scatter(0.08f), aim + Scatter(0.3f), seconds, 0.07f, 0.8f, new Color(3f, 1.5f, 0.6f));
        Schedule(seconds, () =>
        {
            Vector3 burst = target() + Scatter(0.45f);
            Puff(_fire, burst, Vector3.Zero, 0.09f, 0.35f, 0.75f, FireCore, FireEnd);
            Sparks(burst, 5, 3.5f, 0.22f);
            for (int i = 0; i < 4; i++)
            {
                Puff(_smoke, burst + Scatter(0.15f), Scatter(0.35f), Range(0.9f, 1.5f), 0.18f, Range(0.5f, 0.75f),
                    new Color(0.09f, 0.09f, 0.1f, 0.85f), new Color(0.2f, 0.2f, 0.21f, 0f));
            }
        });
    }

    private void MuzzleFlash(Vector3 muzzle, Vector3 target, float size)
    {
        Vector3 forward = (target - muzzle).Normalized();
        Puff(_fire, muzzle + forward * size * 0.35f, forward * 1.5f, 0.07f, size * 1.5f, size * 2.1f, FireCore, FireEnd);
        for (int i = 0; i < 4; i++)
        {
            Puff(_fire, muzzle + forward * size * (0.4f + i * 0.45f), forward * 3f, Range(0.05f, 0.1f),
                size * (1f - i * 0.18f), size * 0.4f, FireCore, FireEnd);
        }
        // The muzzle brake vents to both sides.
        Vector3 side = forward.Cross(Vector3.Up).Normalized();
        for (int i = -1; i <= 1; i += 2)
        {
            Puff(_fire, muzzle + side * i * size * 0.6f, side * i * 2.5f, 0.07f, size * 0.8f, size * 0.3f, FireBody, FireEnd);
            Puff(_smoke, muzzle + side * i * size * 0.5f, side * i * Range(1f, 1.8f) + forward * 0.6f, Range(0.35f, 0.55f),
                size * 0.4f, size * 1.1f, new Color(0.42f, 0.4f, 0.37f, 0.38f), new Color(0.4f, 0.39f, 0.38f, 0f), drag: 3.5f);
        }
        Flash(muzzle, new Color(1f, 0.75f, 0.4f), size * 6f, 2f + size * 5f, 0.09f);
    }

    private void Tracer(Vector3 from, Vector3 to, float seconds, float width, float length, Color color) =>
        _streaks.Emit(new Particle
        {
            Position = from,
            Velocity = (to - from) / seconds,
            Life = seconds,
            StartSize = width,
            EndSize = width,
            Length = Mathf.Min(length, from.DistanceTo(to) * 0.6f),
            StartColor = color,
            EndColor = color
        });

    private void ShellImpact(Vector3 at, float power)
    {
        Puff(_fire, at, Vector3.Zero, 0.1f, 0.35f * power, 0.8f * power, FireCore, FireEnd);
        for (int i = 0; i < 4; i++)
        {
            Puff(_fire, at + Scatter(0.12f), Scatter(0.7f) + Vector3.Up * 0.5f, Range(0.12f, 0.25f),
                0.3f * power, 0.12f, FireBody, FireEnd);
        }
        for (int i = 0; i < 5; i++)
        {
            Color dirt = i % 2 == 0 ? new Color(0.24f, 0.21f, 0.17f, 0.75f) : new Color(0.42f, 0.38f, 0.31f, 0.6f);
            Puff(_smoke, at + Scatter(0.12f), Scatter(0.6f) + Vector3.Up * Range(0.5f, 1.4f), Range(0.4f, 0.8f),
                0.16f * power, Range(0.35f, 0.55f) * power, dirt, dirt with { A = 0f }, drag: 2.5f);
        }
        Sparks(at, (int)(9 * power), 4.5f, 0.3f);
        Chunks(at, 3, 2.2f, 0.06f, new Color(0.2f, 0.18f, 0.15f));
        Pock(at, 0.55f * power, 0.45f);
        Flash(at, new Color(1f, 0.6f, 0.25f), 2.5f, 2.2f, 0.12f);
    }

    // --- Explosions --------------------------------------------------------

    public void SmallExplosion(Vector3 at, float radius)
    {
        Fireball(at, radius, 7);
        Sparks(at, 10, 4f, 0.35f);
        SmokeColumn(at, radius, 4);
        if (at.Y < 1f)
        {
            Pock(at, radius * 1.1f, 0.5f);
        }
        Flash(at, new Color(1f, 0.6f, 0.25f), 3f, 2f + radius * 3f, 0.18f);
    }

    /// <summary>A vehicle blowing up.</summary>
    public void VehicleExplosion(Vector3 at, float size)
    {
        Fireball(at + Vector3.Up * 0.25f, size, 14);
        SmokeColumn(at, size, 9);
        Sparks(at + Vector3.Up * 0.3f, 24, 6.5f, 0.55f);
        Chunks(at + Vector3.Up * 0.3f, 14, 4.5f, 0.12f, new Color(0.12f, 0.12f, 0.13f));
        Ring(at, size * 2.6f, 0.35f);
        Scorch(at, size * 1.7f, 0.75f);
        Flash(at + Vector3.Up * 0.8f, new Color(1f, 0.58f, 0.22f), 7f, 5f, 0.35f);
        Shake(at, 0.28f);
        // Ammunition cooks off a moment later.
        Schedule(Range(0.16f, 0.3f), () => Fireball(at + Scatter(0.25f) + Vector3.Up * 0.5f, size * 0.6f, 6));
    }

    /// <summary>Emphasize a bomber detonation vertically without enlarging its damage-radius ring.</summary>
    public void BomberExplosion(Vector3 at, float radius)
    {
        BombExplosion(at, radius);
        if (ReducedEffects || !CanShowAt(at)) return;
        Puff(_fire, at + Vector3.Up * radius * .8f, Vector3.Up * radius * .7f, .2f,
            radius * .65f, radius * .95f, new Color(2.4f, 1.65f, .7f), FireEnd);
        Puff(_smoke, at + Vector3.Up * radius, Vector3.Up * radius, 1.5f,
            radius * .48f, radius * .91f, new Color(.18f, .16f, .14f, .85f),
            new Color(.24f, .22f, .20f, 0f), drag: 1.5f);
    }

    /// <summary>A heavy bomb. The fireball fills the radius in which it does damage.</summary>
    public void BombExplosion(Vector3 at, float radius)
    {
        Puff(_fire, at + Vector3.Up * 0.4f, Vector3.Zero, 0.13f, radius * 1.4f, radius * 2.4f, new Color(2.8f, 2.3f, 1.4f), FireEnd);
        Fireball(at + Vector3.Up * 0.3f, radius * 0.95f, 22);
        for (int i = 0; i < 9; i++)
        {
            // Dirt thrown up in a crown
            float angle = Mathf.Tau * i / 9f + Range(0f, 0.4f);
            var outward = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
            Color dirt = new(0.27f, 0.23f, 0.18f, 0.9f);
            Puff(_smoke, at + outward * radius * 0.3f, outward * radius * Range(1.1f, 1.8f) + Vector3.Up * Range(1.6f, 3f),
                Range(0.9f, 1.5f), radius * 0.35f, radius * 0.85f, dirt, dirt with { A = 0f }, gravity: 1.6f, drag: 1.8f);
        }
        SmokeColumn(at, radius * 1.05f, 14);
        Sparks(at + Vector3.Up * 0.2f, 34, 9f, 0.7f);
        Chunks(at + Vector3.Up * 0.2f, 18, 6.5f, 0.13f, new Color(0.22f, 0.19f, 0.15f));
        Ring(at, radius * 3f, 0.42f);
        Scorch(at, radius * 1.9f, 0.85f);
        Flash(at + Vector3.Up * 1.2f, new Color(1f, 0.62f, 0.28f), 12f, radius * 5f, 0.45f);
        Shake(at, 0.5f);
    }

    /// <summary>A building going down in a chain of blasts across its footprint.</summary>
    public void BuildingExplosion(Vector3 at, Vector2 footprint)
    {
        int blasts = 3 + (int)(footprint.X * footprint.Y * 0.8f);
        for (int i = 0; i < blasts; i++)
        {
            Vector3 spot = at + new Vector3(
                Range(-0.42f, 0.42f) * footprint.X, Range(0.2f, 0.7f), Range(-0.42f, 0.42f) * footprint.Y);
            Schedule(i * 0.11f + Range(0f, 0.05f), () => VehicleExplosion(spot, Range(0.75f, 1.15f)));
        }
        Schedule(blasts * 0.11f, () =>
        {
            float radius = Mathf.Max(footprint.X, footprint.Y) * 0.55f;
            BombExplosion(at, Mathf.Clamp(radius, 0.9f, 2.2f));
            for (int i = 0; i < 16; i++)
            {
                Vector3 spot = at + new Vector3(Range(-0.5f, 0.5f) * footprint.X, 0.2f, Range(-0.5f, 0.5f) * footprint.Y);
                Color dust = new(0.45f, 0.43f, 0.39f, 0.75f);
                Puff(_smoke, spot, Scatter(0.8f) + Vector3.Up * Range(0.2f, 0.7f), Range(1.6f, 2.8f), 0.6f, Range(1.4f, 2.2f),
                    dust, dust with { A = 0f }, drag: 1.4f);
            }
        });
    }

    private void Fireball(Vector3 at, float radius, int puffs)
    {
        for (int i = 0; i < puffs; i++)
        {
            Vector3 way = RandomDirection();
            way.Y = Mathf.Abs(way.Y) * 0.9f;
            Puff(_fire, at + way * radius * Range(0.05f, 0.35f), way * radius * Range(1.2f, 2.6f) + Vector3.Up * 0.5f,
                Range(0.28f, 0.7f), radius * Range(0.45f, 0.75f), radius * Range(0.7f, 1.15f),
                i % 3 == 0 ? FireCore : FireBody, FireEnd, drag: 3.2f);
        }
    }

    private void SmokeColumn(Vector3 at, float radius, int puffs)
    {
        for (int i = 0; i < puffs; i++)
        {
            float shade = Range(0.05f, 0.16f);
            var color = new Color(shade, shade, shade * 1.05f, Range(0.6f, 0.85f));
            Puff(_smoke, at + Scatter(radius * 0.35f) + Vector3.Up * radius * 0.2f,
                Scatter(radius * 0.5f) + Vector3.Up * Range(0.5f, 1.7f), Range(1.2f, 2.8f),
                radius * 0.45f, radius * Range(0.9f, 1.4f), color, new Color(0.22f, 0.22f, 0.23f, 0f), gravity: -0.25f, drag: 0.8f);
        }
    }

    private void Sparks(Vector3 at, int count, float speed, float life)
    {
        for (int i = 0; i < count; i++)
        {
            Vector3 way = RandomDirection();
            way.Y = Mathf.Abs(way.Y);
            _streaks.Emit(new Particle
            {
                Position = at,
                Velocity = way * speed * Range(0.4f, 1f),
                Gravity = 9f,
                Life = life * Range(0.5f, 1f),
                StartSize = 0.05f,
                EndSize = 0.015f,
                Length = Range(0.15f, 0.4f),
                StartColor = new Color(3f, 1.9f, 0.7f),
                EndColor = new Color(2f, 0.5f, 0.1f, 0.4f)
            });
        }
    }

    private void Chunks(Vector3 at, int count, float speed, float size, Color color)
    {
        for (int i = 0; i < count; i++)
        {
            Vector3 way = RandomDirection();
            way.Y = Mathf.Abs(way.Y) + 0.4f;
            float chunkSize = size * Range(0.5f, 1.3f);
            _chunks.Emit(new Particle
            {
                Position = at,
                Velocity = way * speed * Range(0.35f, 1f),
                Gravity = 11f,
                Life = Range(1.4f, 3.2f),
                StartSize = chunkSize,
                EndSize = chunkSize,
                Angle = Range(0f, 6f),
                Spin = Range(-14f, 14f),
                StartColor = color,
                EndColor = color
            });
        }
    }

    private void Ring(Vector3 at, float radius, float seconds) => _rings.Emit(new Particle
    {
        Position = new Vector3(at.X, 0.07f, at.Z),
        Life = seconds,
        StartSize = radius * 0.3f,
        EndSize = radius * 1.6f,
        StartColor = new Color(0.9f, 0.7f, 0.45f, 0.4f),
        EndColor = new Color(0.6f, 0.4f, 0.25f, 0f)
    });

    private void Scorch(Vector3 at, float size, float darkness) => Mark(_scorch, at, size, darkness, 70f);

    private void Pock(Vector3 at, float size, float darkness) => Mark(_pocks, at, size, darkness, 12f);

    private void Mark(ParticleLayer layer, Vector3 at, float size, float darkness, float seconds)
    {
        if (!CanShowAt(at)) return;
        layer.Emit(new Particle
        {
            // Slightly different heights keep overlapping marks from flickering.
            Position = new Vector3(at.X, 0.02f + Range(0f, 0.012f), at.Z),
            Life = seconds,
            StartSize = size,
            EndSize = size * 1.05f,
            Angle = Range(0f, 6.28f),
            StartColor = new Color(0.03f, 0.028f, 0.025f, darkness),
            EndColor = new Color(0.03f, 0.028f, 0.025f, 0f)
        });
    }

    // --- Ongoing smoke and engines -----------------------------------------

    /// <summary>Smoke, and flames when it is bad, from something damaged. Call about ten times a second.</summary>
    public void DamageSmoke(Vector3 at, float spread, bool burning)
    {
        if (!CanShowAt(at)) return;
        float shade = burning ? 0.08f : 0.28f;
        Puff(_smoke, at + Scatter(spread * 0.4f), Vector3.Up * Range(0.6f, 1.1f) + Scatter(0.15f), Range(0.9f, 1.6f), 0.14f,
            Range(0.4f, 0.7f), new Color(shade, shade, shade, 0.5f), new Color(shade, shade, shade, 0f), gravity: -0.2f);
        if (burning)
        {
            Puff(_fire, at + Scatter(spread * 0.5f), Vector3.Up * Range(0.5f, 0.9f), Range(0.25f, 0.45f), 0.26f, 0.1f, FireBody, FireEnd);
        }
    }

    public void TankExhaust(Vector3 at, Vector3 direction, bool isMoving) =>
        Puff(_smoke, at, direction * Range(0.3f, 0.7f) + Vector3.Up * Range(0.25f, 0.5f), Range(0.4f, 0.8f), 0.07f,
            isMoving ? 0.4f : 0.22f, new Color(0.13f, 0.12f, 0.12f, isMoving ? 0.5f : 0.22f), new Color(0.3f, 0.3f, 0.3f, 0f), drag: 1f);

    public void TrackDust(Vector3 at, Vector3 backward)
    {
        if (ReducedEffects || !CanShowAt(at)) return;
        Puff(_dust, at + Scatter(.08f) with { Y = .08f }, backward * .24f + Vector3.Up * Range(.2f, .42f),
            Range(.55f, .95f), .16f, Range(.42f, .65f),
            new Color(.48f, .42f, .31f, .46f), new Color(.43f, .4f, .32f, 0f), drag: 1.4f);
        _tracks.Emit(new Particle
        {
            Position = at with { Y = .027f },
            Life = TrackSeconds,
            StartSize = .16f,
            EndSize = .16f,
            GroundAspect = 3.8f,
            Angle = Mathf.Atan2(backward.X, -backward.Z),
            StartColor = new Color(.11f, .10f, .08f, .56f),
            EndColor = new Color(.11f, .10f, .08f, 0f)
        });
    }

    /// <summary>A puff of flame from one jet engine. Call about sixty times a second.</summary>
    public void JetExhaust(Vector3 at, Vector3 backward, float thrust)
    {
        Puff(_fire, at + backward * 0.05f, backward * 2.4f * thrust, 0.09f, 0.2f, 0.07f, new Color(2.6f, 1.5f, 0.7f, thrust), FireEnd);
        if (thrust > 0.6f)
        {
            Puff(_fire, at + backward * 0.12f, backward * 3.4f, 0.07f, 0.12f, 0.03f, new Color(1.2f, 1.8f, 3.2f), new Color(0.5f, 0.3f, 1f, 0f));
        }
    }

    /// <summary>The stretch of contrail a wing tip drew between two points.</summary>
    public void Contrail(Vector3 from, Vector3 to, float strength)
    {
        Vector3 way = to - from;
        float length = way.Length();
        if (length is < 0.001f or > 2f) return;

        _trails.Emit(new Particle
        {
            Position = (from + to) * 0.5f,
            Velocity = way / length * 0.05f,
            Life = 0.9f,
            StartSize = 0.05f,
            EndSize = 0.16f,
            Length = length * 1.04f,
            StartColor = new Color(0.9f, 0.93f, 1f, 0.5f * strength),
            EndColor = new Color(0.9f, 0.93f, 1f, 0f)
        });
    }

    /// <summary>Dust blown away from under a hovering jet. Call about thirty times a second.</summary>
    public void Downwash(Vector3 ground)
    {
        float angle = Range(0f, Mathf.Tau);
        var way = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
        Puff(_smoke, ground + way * 0.3f + Vector3.Up * 0.1f, way * Range(1.5f, 2.6f), Range(0.4f, 0.8f), 0.15f, 0.6f,
            new Color(0.55f, 0.53f, 0.48f, 0.3f), new Color(0.55f, 0.53f, 0.48f, 0f), drag: 2f);
    }

    // --- Wrecks ------------------------------------------------------------

    /// <summary>Takes over a destroyed vehicle's model: charred, turret blown off, burning for a while, then gone.</summary>
    public void LeaveVehicleWreck(Node3D model, float size)
    {
        Transform3D place = model.GlobalTransform;
        model.GetParent()?.RemoveChild(model);
        AddChild(model);
        model.GlobalTransform = place;
        Char(model);

        model.Visible = CanShowAt(model.GlobalPosition);
        if (_wrecks.Count == MaxVehicleWrecks)
        {
            _wrecks[0].Root.Visible = false;
            _wrecks[0].Root.QueueFree();
            _wrecks.RemoveAt(0);
        }
        var turret = model.GetNodeOrNull<Node3D>("Turret");
        _wrecks.Add(new Wreck
        {
            Root = model,
            Life = WreckSeconds,
            Size = size,
            Loose = turret,
            LooseRestHeight = turret is null ? 0f : turret.Position.Y * 0.75f,
            LooseVelocity = new Vector3(Range(-0.7f, 0.7f), Range(3f, 4.4f), Range(-0.7f, 0.7f)),
            LooseSpin = new Vector3(Range(-1.2f, 1.2f), Range(-4f, 4f), Range(-1.2f, 1.2f))
        });
    }

    /// <summary>A soldier falls over and stays down for a moment.</summary>
    public void LeaveBody(Node3D model)
    {
        Transform3D place = model.GlobalTransform;
        model.GetParent()?.RemoveChild(model);
        AddChild(model);
        model.GlobalTransform = place;
        var tween = CreateTween();
        tween.TweenProperty(model, "rotation:x", -Mathf.Pi / 2f, 0.32f).SetEase(Tween.EaseType.In).SetTrans(Tween.TransitionType.Quad);
        tween.TweenInterval(3.5);
        tween.TweenProperty(model, "position:y", -0.6f, 1.2f);
        AddRemains(_bodies, MaxBodies, new Remains { Root = model, Tween = tween, Life = 5.02f });
    }

    /// <summary>A building caves in: its charred model sinks into its own dust.</summary>
    public void CollapseBuilding(Node3D model, float height)
    {
        Transform3D place = model.GlobalTransform;
        model.GetParent()?.RemoveChild(model);
        AddChild(model);
        model.GlobalTransform = place;
        Char(model);
        var tween = CreateTween();
        tween.TweenInterval(0.35);
        tween.TweenProperty(model, "position:y", -height * 0.86f, 0.9f).SetEase(Tween.EaseType.In).SetTrans(Tween.TransitionType.Quad);
        tween.Parallel().TweenProperty(model, "rotation:z", Range(-0.1f, 0.1f), 0.9f);
        tween.TweenInterval(12.0);
        tween.TweenProperty(model, "position:y", -height * 1.2f, 3f);
        // The bounded ruin owns its remaining smoke instead of scheduling 40 callbacks that can survive eviction.
        AddRemains(_buildingRemains, MaxBuildingRemains, new Remains
        {
            Root = model, Tween = tween, Life = 16.25f, SmokeOrigin = place.Origin
        });
    }

    /// <summary>A jet shot out of the sky: it keeps going, rolling and burning, until it hits the ground.</summary>
    public void CrashJet(Node3D model, Vector3 velocity)
    {
        Transform3D place = model.GlobalTransform;
        model.GetParent()?.RemoveChild(model);
        AddChild(model);
        model.GlobalTransform = place;
        SmallExplosion(place.Origin, 0.8f);
        Vector3 euler = place.Basis.GetEuler();
        _fallingJets.Add(new FallingJet
        {
            Root = model,
            Velocity = velocity,
            SpinRate = Range(3f, 5.5f) * (_random.Next(2) == 0 ? 1f : -1f),
            Yaw = euler.Y,
            Pitch = euler.X,
            Roll = euler.Z
        });
    }

    private void AdvanceFallingJets(float delta)
    {
        for (int i = _fallingJets.Count - 1; i >= 0; i--)
        {
            var jet = _fallingJets[i];
            jet.Velocity += Vector3.Down * 5.5f * delta;
            jet.Roll += jet.SpinRate * delta;
            jet.Pitch = Mathf.MoveToward(jet.Pitch, 0.7f, delta * 0.9f);
            jet.Root.Position += jet.Velocity * delta;
            jet.Root.Rotation = new Vector3(jet.Pitch, jet.Yaw, jet.Roll);
            Vector3 at = jet.Root.Position;
            for (jet.SmokeTimer -= delta; jet.SmokeTimer <= 0f; jet.SmokeTimer += FallingSmokeSeconds)
            {
                DamageSmoke(at + jet.Velocity * jet.SmokeTimer, 0.3f, burning: true);
            }

            if (at.Y > 0.1f) continue;
            jet.IsLost |= !_mapArea.HasPoint(new Vector2(at.X, at.Z));
            if (jet.IsLost)
            {
                // There is no ground to hit past the edge of the map.
                if (at.Y < -AbyssDepth)
                {
                    jet.Root.QueueFree();
                    _fallingJets.RemoveAt(i);
                }
                continue;
            }

            _fallingJets.RemoveAt(i);
            jet.Root.Position = at with { Y = 0.12f };
            jet.Root.Rotation = new Vector3(0.12f, jet.Yaw, 0.25f);
            VehicleExplosion(at with { Y = 0f }, 1.25f);
            LeaveVehicleWreck(jet.Root, 1.1f);
        }
    }

    private void AdvanceWrecks(float delta)
    {
        for (int i = _wrecks.Count - 1; i >= 0; i--)
        {
            var wreck = _wrecks[i];
            bool vis = CanShowAt(wreck.Root.GlobalPosition);
            if (wreck.Root.Visible != vis) wreck.Root.Visible = vis;
            wreck.Age += delta;
            if (wreck.Age >= wreck.Life)
            {
                wreck.Root.QueueFree();
                _wrecks.RemoveAt(i);
                continue;
            }

            if (wreck.Loose is { } turret && wreck.LooseVelocity != Vector3.Zero)
            {
                wreck.LooseVelocity += Vector3.Down * 11f * delta;
                turret.Position += wreck.LooseVelocity * delta;
                turret.Rotation += wreck.LooseSpin * delta;
                if (turret.Position.Y <= wreck.LooseRestHeight && wreck.LooseVelocity.Y < 0f)
                {
                    turret.Position = turret.Position with { Y = wreck.LooseRestHeight };
                    turret.Rotation = new Vector3(Range(-0.12f, 0.12f), turret.Rotation.Y, Range(0.1f, 0.22f));
                    wreck.LooseVelocity = Vector3.Zero;
                }
            }

            float sinking = wreck.Age - (wreck.Life - WreckSinkSeconds);
            if (sinking > 0f)
            {
                wreck.Root.Position += Vector3.Down * 0.4f * delta;
                wreck.FadeMaterial = FadeCharred(wreck.Root, wreck.FadeMaterial, (wreck.Life - wreck.Age) / WreckSinkSeconds);
            }

            wreck.SmokeTimer -= delta;
            if (wreck.SmokeTimer <= 0f && sinking < 0f)
            {
                float heat = 1f - wreck.Age / wreck.Life;
                wreck.SmokeTimer = Mathf.Lerp(0.3f, 0.06f, heat);
                DamageSmoke(wreck.Root.GlobalPosition + Vector3.Up * 0.3f, 0.45f * wreck.Size, burning: heat > 0.45f);
            }
        }
    }

    private void AddRemains(List<Remains> group, int maximum, Remains remains)
    {
        remains.Root.Visible = CanShowAt(remains.Root.GlobalPosition);
        if (group.Count == maximum)
        {
            RemoveRemains(group[0]);
            group.RemoveAt(0);
        }
        group.Add(remains);
    }

    private static void RemoveRemains(Remains remains)
    {
        if (remains.Tween.IsValid()) remains.Tween.Kill();
        if (!GodotObject.IsInstanceValid(remains.Root)) return;
        remains.Root.Visible = false;
        remains.Root.QueueFree();
    }

    private void AdvanceRemains(List<Remains> group, float delta)
    {
        for (int i = group.Count - 1; i >= 0; i--)
        {
            var remains = group[i];
            remains.Age += delta;
            if (remains.Age >= remains.Life || !GodotObject.IsInstanceValid(remains.Root))
            {
                RemoveRemains(remains);
                group.RemoveAt(i);
                continue;
            }
            bool vis = CanShowAt(remains.Root.GlobalPosition);
            if (remains.Root.Visible != vis) remains.Root.Visible = vis;
            if (remains.SmokeOrigin is not { } origin) continue;
            remains.SmokeTimer -= delta;
            if (remains.SmokeTimer <= 0f && remains.Age < 8.8f)
            {
                remains.SmokeTimer = 0.2f;
                if (CanShowAt(origin))
                    DamageSmoke(origin + Scatter(0.5f) with { Y = 0.2f }, 0.8f, burning: _random.Next(3) == 0);
            }
            if (remains.Life - remains.Age < WreckSinkSeconds)
                remains.FadeMaterial = FadeCharred(remains.Root, remains.FadeMaterial, (remains.Life - remains.Age) / WreckSinkSeconds);
        }
    }

    private StandardMaterial3D FadeCharred(Node3D model, StandardMaterial3D? material, float alpha)
    {
        if (material is null)
        {
            material = (StandardMaterial3D)_burnt.Duplicate();
            material.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
            foreach (var part in ModelLibrary.Meshes(model)) part.MaterialOverride = material;
        }
        material.AlbedoColor = _burnt.AlbedoColor with { A = Mathf.Clamp(alpha, 0f, 1f) };
        return material;
    }

    private void Char(Node3D model)
    {
        foreach (var part in ModelLibrary.Meshes(model))
        {
            part.MaterialOverride = _burnt;
        }
    }

    // --- Shared pieces -----------------------------------------------------

    private void AdvanceRockets(float delta)
    {
        for (int i = _rockets.Count - 1; i >= 0; i--)
        {
            var rocket = _rockets[i];
            rocket.Age += delta;
            float t = Mathf.Min(1f, rocket.Age / rocket.Duration);
            Vector3 target = rocket.Target();
            Vector3 before = rocket.Node.Position;
            Vector3 now = rocket.From.Lerp(target, t) + Vector3.Up * Mathf.Sin(t * Mathf.Pi) * 0.3f;
            rocket.Node.Position = now;
            Vector3 way = now - before;
            if (way.LengthSquared() > 0.00001f)
            {
                rocket.Node.Quaternion = new Quaternion(Vector3.Up, way.Normalized());
            }

            // A puff per stretch flown, so the trail is equally thick at any frame rate.
            Vector3 smoked = rocket.SmokedTo;
            int puffs = (int)(smoked.DistanceTo(now) / RocketSmokeSpacing);
            for (int k = 1; k <= puffs; k++)
            {
                rocket.SmokedTo = smoked.MoveToward(now, k * RocketSmokeSpacing);
                Puff(_smoke, rocket.SmokedTo, Scatter(0.12f), Range(0.5f, 0.9f), 0.1f, 0.3f,
                    new Color(0.8f, 0.8f, 0.78f, 0.55f), new Color(0.75f, 0.75f, 0.75f, 0f));
            }
            if (puffs > 0)
            {
                Puff(_fire, before, Vector3.Zero, 0.06f, 0.24f, 0.12f, FireCore, FireEnd);
            }

            if (t >= 1f)
            {
                rocket.Node.QueueFree();
                _rockets.RemoveAt(i);
                rocket.OnHit(target);
            }
        }
    }

    private void Flash(Vector3 at, Color color, float energy, float range, float seconds)
    {
        if (ReducedEffects || !CanShowAt(at)) return;
        FlashLight? light = _lights.Find(l => l.Age >= l.Life);
        if (light is null && _lights.Count == MaxFlashLights)
            light = _lights[0]; // Recycle the oldest active flash.
        if (light is null)
        {
            light = new FlashLight { Node = new OmniLight3D { ShadowEnabled = false } };
            AddChild(light.Node);
        }
        else
        {
            _lights.Remove(light);
        }
        _lights.Add(light); // chronological order, even after reuse
        light.Node.Position = at + Vector3.Up * 0.3f;
        light.Node.LightColor = color;
        light.Node.OmniRange = range;
        light.Energy = energy;
        light.Age = 0f;
        light.IsShown = false;
        light.Life = seconds;
        light.Node.LightEnergy = energy;
        light.Node.Visible = true;
    }

    private void AdvanceLights(float delta)
    {
        foreach (var light in _lights)
        {
            if (light.IsShown) light.Age += delta;
            light.IsShown = true;
            float left = Mathf.Max(0f, 1f - light.Age / light.Life);
            light.Node.LightEnergy = light.Energy * left * left;
            light.Node.Visible = left > 0f && !ReducedEffects && CanShowAt(light.Node.Position);
        }
    }

    private void Shake(Vector3 at, float strength)
    {
        if (ReducedEffects || !CanShowAt(at)) return;
        // Only what is near the middle of the screen rattles the camera.
        Vector3 offset = at - _camera.GlobalPosition;
        Vector3 forward = -_camera.GlobalBasis.Z;
        float distance = (offset - forward * offset.Dot(forward)).Length();
        float nearness = Mathf.Clamp(1.2f - distance / _camera.Size, 0f, 1f);
        _shake = Mathf.Min(0.8f, Mathf.Max(_shake, strength * nearness));
    }

    private static void Puff(
        ParticleLayer layer, Vector3 at, Vector3 velocity, float life, float startSize, float endSize,
        Color start, Color end, float gravity = 0f, float drag = 0f) =>
        layer.Emit(new Particle
        {
            Position = at,
            Velocity = velocity,
            Gravity = gravity,
            Drag = drag,
            Life = life,
            // Sizes are given as radii of the visible puff, which fades out before the edge of its quad.
            StartSize = startSize * 2f,
            EndSize = endSize * 2f,
            Angle = (at.X * 12.9f + at.Z * 78.2f + at.Y * 37.7f) % Mathf.Tau,
            Spin = (at.X * 5.3f + at.Y * 9.1f) % 1f - 0.5f,
            StartColor = start,
            EndColor = end
        });

    private void Schedule(float seconds, Action run) => _scheduled.Add((_time + seconds, run));

    private float Range(float min, float max) => min + (max - min) * _random.NextSingle();

    private Vector3 Scatter(float amount) => new(Range(-amount, amount), Range(-amount, amount), Range(-amount, amount));

    private Vector3 RandomDirection()
    {
        float y = Range(-1f, 1f);
        float angle = Range(0f, Mathf.Tau);
        float flat = Mathf.Sqrt(1f - y * y);
        return new Vector3(Mathf.Cos(angle) * flat, y, Mathf.Sin(angle) * flat);
    }
}
