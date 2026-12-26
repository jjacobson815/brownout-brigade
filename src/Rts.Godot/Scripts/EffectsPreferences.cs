using Godot;

namespace Rts.GodotApp;

/// <summary>Cosmetic preference, separate from rules and save games.</summary>
public static class EffectsPreferences
{
    private const string Path = "user://settings.cfg";

    public static bool Load()
    {
        using var file = new ConfigFile();
        return file.Load(Path) == Error.Ok && file.GetValue("interface", "reduced_effects", false).AsBool();
    }

    public static void Save(bool enabled)
    {
        using var file = new ConfigFile();
        file.Load(Path);
        file.SetValue("interface", "reduced_effects", enabled);
        Error result = file.Save(Path);
        if (result != Error.Ok) GD.PushWarning($"Could not save reduced effects setting: {result}");
    }
}
