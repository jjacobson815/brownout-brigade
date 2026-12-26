using Godot;

namespace Rts.GodotApp;

public enum MatchSpeed
{
    Half,
    Normal,
    OneAndHalf,
    Double
}

/// <summary>Presentation pacing only; the simulation always consumes its original fixed ticks.</summary>
public static class MatchSpeedPreferences
{
    private const string SettingsPath = "user://settings.cfg";
    public static double Multiplier(MatchSpeed speed) => speed switch
    {
        MatchSpeed.Half => .5,
        MatchSpeed.OneAndHalf => 1.5,
        MatchSpeed.Double => 2,
        _ => 1
    };
    public static string Label(MatchSpeed speed) => speed switch
    {
        MatchSpeed.Half => "0.5×",
        MatchSpeed.OneAndHalf => "1.5×",
        MatchSpeed.Double => "2×",
        _ => "1×"
    };
    public static MatchSpeed Load()
    {
        using var file = new ConfigFile();
        if (file.Load(SettingsPath) != Error.Ok) return MatchSpeed.Normal;
        var value = (MatchSpeed)file.GetValue("interface", "match_speed", (int)MatchSpeed.Normal).AsInt32();
        return Enum.IsDefined(value) ? value : MatchSpeed.Normal;
    }
    public static void Save(MatchSpeed speed)
    {
        using var file = new ConfigFile();
        file.Load(SettingsPath);
        file.SetValue("interface", "match_speed", (int)speed);
        Error result = file.Save(SettingsPath);
        if (result != Error.Ok) GD.PushWarning($"Could not save match speed: {result}");
    }
}
