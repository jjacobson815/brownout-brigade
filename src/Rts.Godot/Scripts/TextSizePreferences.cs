using Godot;

namespace Rts.GodotApp;

public enum UiTextSize { Normal, Large }

/// <summary>Local UI text only. Store each unscaled theme size so live toggles cannot compound.</summary>
public static class TextSizePreferences
{
    private const string SettingsPath = "user://settings.cfg";
    private const string NormalSizeMeta = "bb_normal_text_size";
    private const string TooltipSizeMeta = "bb_normal_tooltip_size";
    private static UiTextSize? _current;
    public static UiTextSize Current => _current ??= Load();
    public static int Scaled(int normal) => Current == UiTextSize.Large ? (normal * 5 + 2) / 4 : normal;

    public static UiTextSize Load()
    {
        using var file = new ConfigFile();
        if (file.Load(SettingsPath) != Error.Ok) return UiTextSize.Normal;
        var size = (UiTextSize)file.GetValue("interface", "text_size", (int)UiTextSize.Normal).AsInt32();
        return Enum.IsDefined(size) ? size : UiTextSize.Normal;
    }

    public static void Save(UiTextSize size)
    {
        if (!Enum.IsDefined(size)) return;
        _current = size;
        using var file = new ConfigFile();
        file.Load(SettingsPath);
        file.SetValue("interface", "text_size", (int)size);
        Error result = file.Save(SettingsPath);
        if (result != Error.Ok) GD.PushWarning($"Could not save text size: {result}");
    }

    /// <summary>Only theme fonts on UI Controls/menus, never a Node3D, camera, viewport or match scale.</summary>
    public static void ApplyTree(Node root)
    {
        if (root is OptionButton option)
        {
            var popup = option.GetPopup();
            if (!popup.HasMeta(NormalSizeMeta)) popup.SetMeta(NormalSizeMeta, popup.GetThemeFontSize("font_size"));
            popup.AddThemeFontSizeOverride("font_size", Scaled(popup.GetMeta(NormalSizeMeta).AsInt32()));
        }
        if (root is Control control && control is (Label or BaseButton or ItemList or LineEdit))
        {
            if (!control.HasMeta(NormalSizeMeta))
                control.SetMeta(NormalSizeMeta, control.GetThemeFontSize("font_size"));
            control.AddThemeFontSizeOverride("font_size", Scaled(control.GetMeta(NormalSizeMeta).AsInt32()));
        }
        if (root is Control tooltipOwner && !string.IsNullOrEmpty(tooltipOwner.TooltipText))
        {
            // Godot-generated native tooltips inherit the owner's theme. Scope the override
            // to this control; preserve any existing local theme and never edit the global theme.
            if (!tooltipOwner.HasMeta(TooltipSizeMeta))
            {
                tooltipOwner.SetMeta(TooltipSizeMeta, tooltipOwner.GetThemeFontSize("font_size", "TooltipLabel"));
                using var local = tooltipOwner.Theme?.Duplicate() as Theme ?? new Theme();
                local.SetFontSize("font_size", "TooltipLabel", Scaled(tooltipOwner.GetMeta(TooltipSizeMeta).AsInt32()));
                tooltipOwner.Theme = local;
            }
            else if (tooltipOwner.Theme is { } local)
            {
                local.SetFontSize("font_size", "TooltipLabel", Scaled(tooltipOwner.GetMeta(TooltipSizeMeta).AsInt32()));
            }
        }
        foreach (Node child in root.GetChildren()) ApplyTree(child);
        if (root is SidebarUI sidebar) sidebar.ApplyTextLayout();
        if (root is FieldGuidePage guide) guide.ApplyTextLayout();
    }

    /// <summary>Keep long menu/briefing/result contents inside a fixed viewport-friendly scroll frame.</summary>
    public static void AddScrollablePanel(CenterContainer center, PanelContainer panel, Vector2 frameSize)
    {
        var scroll = new ScrollContainer { Name = "PageScrollFrame", CustomMinimumSize = frameSize,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        center.AddChild(scroll);
        panel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        panel.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        scroll.AddChild(panel);
    }
}
