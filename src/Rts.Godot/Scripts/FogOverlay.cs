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
        float step = FadePerSecond * delta;
        for (int i = 0; i < _explored.Length; i++)
        {
            var state = visibility.States[i];
            _explored[i] = Mathf.MoveToward(_explored[i], state == VisibilityState.Unexplored ? 0f : 1f, step);
            _visible[i] = Mathf.MoveToward(_visible[i], state == VisibilityState.Visible ? 1f : 0f, step);
            _pixels[i * 2] = (byte)(_explored[i] * 255f);
            _pixels[i * 2 + 1] = (byte)(_visible[i] * 255f);
        }
        _image.SetData(_width, _height, false, Image.Format.Rg8, _pixels);
        _texture.Update(_image);
    }
}
