using Godot;

namespace Rts.GodotApp;

/// <summary>Health always has a proportional filled length. Alternate palettes use a constant high-contrast fill.</summary>
public static class HealthBar
{
    /// <summary>The camera never turns, so bars that share its yaw always run straight across the screen.</summary>
    public const float YawDegrees = 45f;

    public static StandardMaterial3D CreateFillMaterial() => new()
    {
        AlbedoColor = new Color(0.2f, 0.9f, 0.25f),
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
    };

    public static void Update(MeshInstance3D fill, StandardMaterial3D material, float ratio, float fullWidth, bool highContrast = false)
    {
        float clamped = Mathf.Clamp(ratio, 0f, 1f);
        fill.Scale = new Vector3(Mathf.Max(0.02f, clamped), 1f, 1f);
        fill.Position = new Vector3(-(1f - clamped) * fullWidth * 0.5f, fill.Position.Y, fill.Position.Z);
        material.AlbedoColor = highContrast ? new Color("#F8F8ED") : clamped > 0.5f
            ? new Color(0.2f, 0.92f, 0.25f)
            : clamped > 0.25f
                ? new Color(0.95f, 0.82f, 0.15f)
                : new Color(0.95f, 0.2f, 0.2f);
    }
}
