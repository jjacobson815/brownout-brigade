using Godot;
using Rts.Core.World;

namespace Rts.GodotApp;

public partial class MapPreview : Control
{
    public MapDefinition? Map { get; set; }

    public override void _Draw()
    {
        if (Map is not { } map) return;
        float scale = Mathf.Min((Size.X - 12) / map.Width, (Size.Y - 12) / map.Height);
        Vector2 extent = new(map.Width * scale, map.Height * scale);
        Vector2 origin = (Size - extent) / 2;
        DrawRect(new Rect2(origin, extent), new Color("#3a483e"));
        void Rect(MapRectangle r, Color color) => DrawRect(new Rect2(origin + new Vector2(r.X, r.Y) * scale,
            new Vector2(r.Width, r.Height) * scale), color);
        foreach (var r in map.Blocked) Rect(r, new Color("#778282"));
        foreach (var r in map.Opaque) Rect(r, new Color("#a5adb0"));
        foreach (var ore in map.Ore) Rect(ore.Rectangle, new Color("#dfb34f"));
        foreach (var start in map.Starts)
        {
            var point = origin + new Vector2(start.Conyard.X + 1.5f, start.Conyard.Y + 1.5f) * scale;
            DrawCircle(point, Mathf.Max(5f, scale * 1.5f), start.PlayerId == 1 ? new Color("#72b8ff") : new Color("#f37766"));
        }
        DrawRect(new Rect2(origin, extent), new Color("#a3b5a8"), false, 2f);
    }
}
