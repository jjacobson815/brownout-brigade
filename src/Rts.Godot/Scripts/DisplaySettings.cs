using Godot;

namespace Rts.GodotApp;

/// <summary>
/// Full Screen setting (sidebar toggle, F11 or Alt+Enter), remembered in user://settings.cfg.
/// </summary>
public partial class DisplaySettings : Node
{
    private const string SettingsPath = "user://settings.cfg";
    private const string Section = "display";
    private const string FullScreenKey = "full_screen";

    private Window.ModeEnum _windowedMode = Window.ModeEnum.Windowed;

    public bool IsFullScreen { get; private set; }

    public override void _Ready()
    {
        var config = new ConfigFile();
        if (config.Load(SettingsPath) == Error.Ok && config.GetValue(Section, FullScreenKey, false).AsBool())
        {
            Apply(fullScreen: true);
        }
    }

    // _Input rather than _UnhandledInput, so a focused button cannot take the Enter of Alt+Enter.
    public override void _Input(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key) return;

        bool isAltEnter = key.AltPressed && key.Keycode is (Key.Enter or Key.KpEnter);
        if (key.Keycode == Key.F11 || isAltEnter)
        {
            SetFullScreen(!IsFullScreen);
            GetViewport().SetInputAsHandled();
        }
    }

    public void SetFullScreen(bool fullScreen)
    {
        Apply(fullScreen);

        var config = new ConfigFile();
        config.Load(SettingsPath); // Keeps any other settings; a missing file just starts empty.
        config.SetValue(Section, FullScreenKey, fullScreen);
        Error error = config.Save(SettingsPath);
        if (error != Error.Ok)
        {
            GD.PushWarning($"Could not save {SettingsPath}: {error}");
        }
    }

    private void Apply(bool fullScreen)
    {
        Window window = GetWindow();
        if (fullScreen && !IsFullScreen && window.Mode is not (Window.ModeEnum.Fullscreen or Window.ModeEnum.ExclusiveFullscreen))
        {
            _windowedMode = window.Mode; // So leaving full screen returns to a maximized window if it was one.
        }
        IsFullScreen = fullScreen;

        // Borderless full screen, which keeps Alt+Tab quick.
        window.Mode = fullScreen ? Window.ModeEnum.Fullscreen : _windowedMode;
    }
}
