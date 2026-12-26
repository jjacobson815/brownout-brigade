using Godot;

namespace Rts.GodotApp;

public enum TeamPalette
{
    Standard,
    SkyOrange,
    YellowBlue
}

/// <summary>
/// Two alternate pairs from Masataka Okabe and Kei Ito, Color Universal Design:
/// https://jfly.uni-koeln.de/color/#pallet . Shape and bar length remain independent cues.
/// </summary>
public static class TeamPalettePreferences
{
    private const string SettingsPath = "user://settings.cfg";
    public static string Label(TeamPalette palette) => palette switch
    {
        TeamPalette.SkyOrange => "Sky blue / orange",
        TeamPalette.YellowBlue => "Yellow / deep blue",
        _ => "Standard (blue / red)"
    };
    public static string OwnName(TeamPalette palette) => palette switch
    {
        TeamPalette.SkyOrange => "Sky blue",
        TeamPalette.YellowBlue => "Yellow",
        _ => "Blue"
    };
    public static string OpponentName(TeamPalette palette) => palette switch
    {
        TeamPalette.SkyOrange => "Orange",
        TeamPalette.YellowBlue => "Deep blue",
        _ => "Red"
    };
    public static Color ModelColor(TeamPalette palette, bool own) => palette switch
    {
        TeamPalette.SkyOrange => new Color(own ? "#56B4E9" : "#E69F00"),
        TeamPalette.YellowBlue => new Color(own ? "#F0E442" : "#0072B2"),
        _ => own ? new Color(.22f, .52f, .92f) : new Color(.88f, .24f, .22f)
    };
    public static Color MinimapColor(TeamPalette palette, bool own, bool building)
    {
        if (palette != TeamPalette.Standard) return ModelColor(palette, own);
        return !own ? new Color(1f, .30f, .28f)
            : building ? new Color(.32f, .72f, 1f) : new Color(.37f, 1f, .48f);
    }

    public static TeamPalette Load()
    {
        using var file = new ConfigFile();
        if (file.Load(SettingsPath) != Error.Ok) return TeamPalette.Standard;
        var value = (TeamPalette)file.GetValue("interface", "team_palette", (int)TeamPalette.Standard).AsInt32();
        return Enum.IsDefined(value) ? value : TeamPalette.Standard;
    }
    public static void Save(TeamPalette palette)
    {
        using var file = new ConfigFile();
        file.Load(SettingsPath);
        file.SetValue("interface", "team_palette", (int)palette);
        Error result = file.Save(SettingsPath);
        if (result != Error.Ok) GD.PushWarning($"Could not save team palette: {result}");
    }
}
