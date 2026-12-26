using Godot;

namespace Rts.GodotApp;

/// <summary>Health always has a proportional filled length. Alternate palettes use a constant high-contrast fill.</summary>
public static class HealthBar
{
    /// <summary>The camera never turns, so bars that share its yaw always run straight across the screen.</summary>
    public const float YawDegrees = 45f;

    private static readonly StandardMaterial3D GreenMaterial = MakeShared(new Color(0.2f, 0.92f, 0.25f));
    private static readonly StandardMaterial3D YellowMaterial = MakeShared(new Color(0.95f, 0.82f, 0.15f));
    private static readonly StandardMaterial3D RedMaterial = MakeShared(new Color(0.95f, 0.2f, 0.2f));
    private static readonly StandardMaterial3D HighContrastMaterial = MakeShared(new Color("#F8F8ED"));
    public static readonly StandardMaterial3D BackgroundMaterial = MakeShared(new Color(0.1f, 0.1f, 0.1f));

    private static StandardMaterial3D MakeShared(Color color) => new()
    {
        AlbedoColor = color,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
    };

    public static StandardMaterial3D CreateFillMaterial() => GreenMaterial;

    public static StandardMaterial3D SelectMaterial(float clampedRatio, bool highContrast) =>
        highContrast ? HighContrastMaterial
        : clampedRatio > 0.5f ? GreenMaterial
        : clampedRatio > 0.25f ? YellowMaterial
        : RedMaterial;

    public static void Update(MeshInstance3D fill, StandardMaterial3D material, float ratio, float fullWidth, bool highContrast = false)
    {
        Update(fill, ratio, fullWidth, highContrast);
    }

    public static void Update(MeshInstance3D fill, float ratio, float fullWidth, bool highContrast = false)
    {
        float clamped = Mathf.Clamp(ratio, 0f, 1f);
        fill.Scale = new Vector3(Mathf.Max(0.02f, clamped), 1f, 1f);
        fill.Position = new Vector3(-(1f - clamped) * fullWidth * 0.5f, fill.Position.Y, fill.Position.Z);
        StandardMaterial3D targetMat = SelectMaterial(clamped, highContrast);
        if (!ReferenceEquals(fill.MaterialOverride, targetMat))
        {
            fill.MaterialOverride = targetMat;
        }
    }
}
