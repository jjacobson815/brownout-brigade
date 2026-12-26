using Godot;

namespace Rts.GodotApp;

public struct Particle
{
    public Vector3 Position;
    public Vector3 Velocity;

    /// <summary>Downward acceleration; negative for hot smoke that rises.</summary>
    public float Gravity;
    public float Drag;
    public float Age;
    public float Life;
    public float StartSize;
    public float EndSize;
    public float Angle;
    public float Spin;

    /// <summary>Length of a streak, in world units.</summary>
    public float Length;
    /// <summary>Optional long-axis scale for ground marks; zero means square.</summary>
    public float GroundAspect;
    public Color StartColor;
    public Color EndColor;
    public bool IsShown;
}

public enum ParticleShape
{
    /// <summary>A quad that always faces the camera.</summary>
    Billboard,
    /// <summary>A quad lying on the ground.</summary>
    Ground,
    /// <summary>A camera-facing quad stretched along its direction of flight.</summary>
    Streak,
    /// <summary>A tumbling solid chunk that bounces.</summary>
    Chunk
}

/// <summary>
/// Many short-lived particles of one look, drawn in a single call. Simulated here rather than on the GPU so that every
/// effect is one method call with full control over timing.
/// </summary>
public partial class ParticleLayer : MultiMeshInstance3D
{
    private const int FloatsPerInstance = 16;

    private readonly Particle[] _particles;
    private readonly float[] _buffer;
    private readonly ParticleShape _shape;
    private int _count;

    /// <summary>Where chunks find ground to bounce on. Past it they keep falling.</summary>
    public Rect2 Ground { get; init; }

    public ParticleLayer(string name, ParticleShape shape, Material material, int capacity)
    {
        Name = name;
        _shape = shape;
        _particles = new Particle[capacity];
        _buffer = new float[capacity * FloatsPerInstance];

        Mesh mesh = shape == ParticleShape.Chunk
            ? new BoxMesh { Size = new Vector3(1f, 0.6f, 0.8f) }
            : new QuadMesh { Size = Vector2.One };
        Multimesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = mesh,
            InstanceCount = capacity,
            VisibleInstanceCount = 0
        };
        MaterialOverride = material;
        CastShadow = shape == ParticleShape.Chunk ? ShadowCastingSetting.On : ShadowCastingSetting.Off;
        CustomAabb = new Aabb(new Vector3(-500f, -50f, -500f), new Vector3(1000f, 100f, 1000f));
    }

    /// <summary>Adds a particle. When the layer is full the oldest one makes room.</summary>
    public void Emit(in Particle particle)
    {
        if (_count == _particles.Length)
        {
            Array.Copy(_particles, 1, _particles, 0, _count - 1);
            _count--;
        }
        _particles[_count++] = particle;
    }

    public void Clear()
    {
        _count = 0;
        Multimesh.VisibleInstanceCount = 0;
    }

    public void Advance(float delta, Basis cameraBasis, Func<Vector3, bool>? canShow = null)
    {
        // Compacting in order keeps the draw order stable, so overlapping smoke does not flicker.
        int alive = 0, shown = 0;
        for (int i = 0; i < _count; i++)
        {
            Particle p = _particles[i];
            // A new particle is drawn once before it ages, or a slow frame would swallow the shortest flashes. Streaks are the
            // exception: tracers have to arrive together with the impact scheduled for them.
            float step = p.IsShown || _shape == ParticleShape.Streak ? delta : 0f;
            p.IsShown = true;
            p.Age += step;
            if (p.Age >= p.Life) continue;

            p.Velocity.Y -= p.Gravity * step;
            p.Velocity *= Mathf.Max(0f, 1f - p.Drag * step);
            p.Position += p.Velocity * step;
            p.Angle += p.Spin * step;
            if (_shape == ParticleShape.Chunk && p.Position.Y < 0.05f && p.Velocity.Y < 0f &&
                Ground.HasPoint(new Vector2(p.Position.X, p.Position.Z)))
            {
                p.Position.Y = 0.05f;
                p.Velocity = new Vector3(p.Velocity.X * 0.5f, -p.Velocity.Y * 0.35f, p.Velocity.Z * 0.5f);
                p.Spin *= 0.5f;
            }

            _particles[alive] = p;
            // Age and retain hidden particles, but compact only currently visible origins into the draw buffer.
            // This preserves FIFO eviction and prevents hidden effects from casting shadows or drawing over fog.
            if (canShow is null || canShow(p.Position)) Write(shown++, p, cameraBasis);
            alive++;
        }

        _count = alive;
        Multimesh.VisibleInstanceCount = shown;
        if (shown > 0)
        {
            Multimesh.Buffer = _buffer;
        }
    }

    private void Write(int index, in Particle p, Basis cameraBasis)
    {
        float t = p.Age / p.Life;
        float size = Mathf.Lerp(p.StartSize, p.EndSize, 1f - (1f - t) * (1f - t));
        Color color = p.StartColor.Lerp(p.EndColor, t);

        Vector3 x, y, z;
        switch (_shape)
        {
            case ParticleShape.Ground:
                (float gs, float gc) = Mathf.SinCos(p.Angle);
                x = new Vector3(gc, 0f, gs) * size;
                y = new Vector3(gs, 0f, -gc) * size * (p.GroundAspect > 0f ? p.GroundAspect : 1f);
                z = Vector3.Up;
                break;

            case ParticleShape.Streak:
                Vector3 along = p.Velocity.IsZeroApprox() ? Vector3.Up : p.Velocity.Normalized();
                x = along.Cross(cameraBasis.Z).Normalized() * size;
                y = along * p.Length;
                z = cameraBasis.Z;
                break;

            case ParticleShape.Chunk:
                Basis tumble = Basis.FromEuler(new Vector3(p.Angle, p.Angle * 1.7f, p.Angle * 0.6f));
                float shrink = size * Mathf.Min(1f, (1f - t) * 5f);
                x = tumble.X * shrink;
                y = tumble.Y * shrink;
                z = tumble.Z * shrink;
                break;

            default:
                (float s, float c) = Mathf.SinCos(p.Angle);
                x = (cameraBasis.X * c + cameraBasis.Y * s) * size;
                y = (cameraBasis.Y * c - cameraBasis.X * s) * size;
                z = cameraBasis.Z;
                break;
        }

        // The camera is orthographic, so moving a quad toward it changes nothing on screen, and keeps the ground from cutting
        // off its lower half.
        Vector3 at = p.Position;
        if (_shape == ParticleShape.Billboard)
        {
            at += cameraBasis.Z * size * 0.6f;
        }

        int o = index * FloatsPerInstance;
        _buffer[o] = x.X; _buffer[o + 1] = y.X; _buffer[o + 2] = z.X; _buffer[o + 3] = at.X;
        _buffer[o + 4] = x.Y; _buffer[o + 5] = y.Y; _buffer[o + 6] = z.Y; _buffer[o + 7] = at.Y;
        _buffer[o + 8] = x.Z; _buffer[o + 9] = y.Z; _buffer[o + 10] = z.Z; _buffer[o + 11] = at.Z;
        _buffer[o + 12] = color.R; _buffer[o + 13] = color.G; _buffer[o + 14] = color.B; _buffer[o + 15] = color.A;
    }
}
