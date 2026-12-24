using Godot;

namespace Rts.GodotApp;

/// <summary>Original faceted low rubble and taller cliffs, instanced once per terrain cell.
/// Every vertex remains inside a radius of .38 tiles so rotation cannot extend it into a walkable cell.</summary>
internal static class TerrainRockMesh
{
    public static Transform3D InstanceTransform(int x, int y)
    {
        // Coordinate-derived visual variation does not advance the simulation RNG.
        uint variant = unchecked((uint)x * 73856093u ^ (uint)y * 19349663u);
        float angle = (variant % 16) * Mathf.Tau / 16f;
        float scaleY = .86f + (variant % 7) * .035f;
        var basis = new Basis(Vector3.Up, angle).Scaled(new Vector3(1f, scaleY, 1f));
        return new Transform3D(basis, new Vector3(x + .5f, 0f, y + .5f));
    }

    public static ArrayMesh Create(bool opaque, Material material)
    {
        float height = opaque ? 1.28f : .44f;
        // Asymmetric footprint, staggered upper ring and irregular summit.
        var ring = new Vector2[]
        {
            new(-.34f, -.13f), new(-.10f, -.35f), new(.24f, -.23f),
            new(.36f, .05f), new(.15f, .33f), new(-.27f, .25f)
        };
        float[] rise = [ .68f, .91f, .74f, 1f, .78f, .62f ];
        var lower = ring.Select(p => new Vector3(p.X, 0f, p.Y)).ToArray();
        float shoulder = opaque ? .78f : .54f;
        var upper = ring.Select((p, i) => new Vector3(p.X * shoulder + .025f, height * rise[i], p.Y * shoulder - .015f)).ToArray();
        var summit = new Vector3(-.035f, height, .045f);
        using var surface = new SurfaceTool();
        surface.Begin(Mesh.PrimitiveType.Triangles);
        surface.SetMaterial(material);
        void Triangle(Vector3 a, Vector3 b, Vector3 c)
        {
            // Godot uses clockwise winding. Assign the flat outward normal explicitly.
            Vector3 normal = (c - a).Cross(b - a).Normalized();
            foreach (Vector3 v in new[] { a, b, c })
            {
                surface.SetNormal(normal);
                surface.AddVertex(v);
            }
        }
        for (int i = 0; i < ring.Length; i++)
        {
            int j = (i + 1) % ring.Length;
            Triangle(lower[i], lower[j], upper[i]);
            Triangle(lower[j], upper[j], upper[i]);
            Triangle(upper[i], upper[j], summit);
        }
        return surface.Commit();
    }
}
