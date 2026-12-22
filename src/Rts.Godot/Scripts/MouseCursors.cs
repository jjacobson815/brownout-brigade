using Godot;

namespace Rts.GodotApp;

public enum PlayfieldCursor
{
    Arrow,
    Move,
    Attack
}

/// <summary>
/// The cursor images that announce what a click on the playfield will do. They only replace the default cursor shape, so
/// the sidebar keeps its own arrow.
/// </summary>
public static class MouseCursors
{
    private static readonly Vector2 Hotspot = new(20f, 20f); // the center of both images

    public static void Load()
    {
        SetImage(Input.CursorShape.Move, "res://Assets/Cursors/move.svg");
        SetImage(Input.CursorShape.Cross, "res://Assets/Cursors/attack.svg");
    }

    // Godot keeps the cursors until after the renderer has shut down, so give it plain images instead of textures.
    private static void SetImage(Input.CursorShape shape, string path) =>
        Input.SetCustomMouseCursor(GD.Load<Texture2D>(path).GetImage(), shape, Hotspot);

    public static void Show(PlayfieldCursor cursor) => Input.SetDefaultCursorShape(cursor switch
    {
        PlayfieldCursor.Move => Input.CursorShape.Move,
        PlayfieldCursor.Attack => Input.CursorShape.Cross,
        _ => Input.CursorShape.Arrow
    });
}
