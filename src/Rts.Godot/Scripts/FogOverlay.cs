using Godot;
using Rts.Core.Simulation;
using Rts.Core.Vision;

namespace Rts.GodotApp;

/// <summary>Draws the player's shroud and fog of war over the whole view, fading as knowledge changes.</summary>
public partial class FogOverlay : MeshInstance3D
{
    private const float FadePerSecond = 5f;

    private readonly float[] _explored;
    private readonly float[] _visible;
    private readonly byte[] _pixels;
    private readonly Image _image;
    private readonly ImageTexture _texture;
    private readonly int _width;
    private readonly int _height;
    private VisibilitySnapshot? _lastVisibility;
    private bool _isFading = true;

    public FogOverlay(int width, int height)
    {
        Name = "FogOverlay";
        (_width, _height) = (width, height);
        _explored = new float[width * height];
        _visible = new float[width * height];
        _pixels = new byte[width * height * 2];
        _image = Image.CreateFromData(width, height, false, Image.Format.Rg8, _pixels);
        _texture = ImageTexture.CreateFromImage(_image);

        var material = new ShaderMaterial
        {
            Shader = GD.Load<Shader>("res://Shaders/fog.gdshader"),
            RenderPriority = -127 // over scorch marks, under smoke and fire
        };
        material.SetShaderParameter("knowledge", _texture);
        material.SetShaderParameter("map_size", new Vector2(width, height));
        Mesh = new QuadMesh { Size = Vector2.One };
        MaterialOverride = material;
        CastShadow = ShadowCastingSetting.Off;
        CustomAabb = new Aabb(new Vector3(-1000f, -1000f, -1000f), new Vector3(2000f, 2000f, 2000f));
    }

    public override void _ExitTree()
    {
        // These resources belong to this one match, not the shared asset cache. Release the texture
        // binding before its wrapper so a restarted match does not depend on finalizer timing.
        var material = MaterialOverride as ShaderMaterial;
        var mesh = Mesh;
        MaterialOverride = null;
        Mesh = null;
        if (material is not null)
        {
            material.SetShaderParameter("knowledge", default);
            material.Dispose();
        }
        mesh?.Dispose();
        _texture.Dispose();
        _image.Dispose();
    }

    public void Advance(VisibilitySnapshot visibility, float delta)
    {
        if (ReferenceEquals(_lastVisibility, visibility) && !_isFading)
        {
            return;
        }
        _lastVisibility = visibility;

        float step = FadePerSecond * delta;
        bool stillFading = false;
        bool anyPixelChanged = false;
        var states = visibility.States;
        for (int i = 0; i < _explored.Length; i++)
        {
            var state = states[i];
            float targetExplored = state == VisibilityState.Unexplored ? 0f : 1f;
            float targetVisible = state == VisibilityState.Visible ? 1f : 0f;
            float e = Mathf.MoveToward(_explored[i], targetExplored, step);
            float v = Mathf.MoveToward(_visible[i], targetVisible, step);
            _explored[i] = e;
            _visible[i] = v;
            if (e != targetExplored || v != targetVisible)
            {
                stillFading = true;
            }
            byte eb = (byte)(e * 255f);
            byte vb = (byte)(v * 255f);
            int p = i * 2;
            if (_pixels[p] != eb || _pixels[p + 1] != vb)
            {
                _pixels[p] = eb;
                _pixels[p + 1] = vb;
                anyPixelChanged = true;
            }
        }
        _isFading = stillFading;
        if (anyPixelChanged)
        {
            _image.SetData(_width, _height, false, Image.Format.Rg8, _pixels);
            _texture.Update(_image);
        }
    }
}
