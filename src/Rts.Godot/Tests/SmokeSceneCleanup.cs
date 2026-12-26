using Godot;

namespace Rts.GodotApp;

/// <summary>Let scene-owned native resources and managed wrappers finish teardown before a smoke exits Godot.</summary>
internal static class SmokeSceneCleanup
{
    public static async Task Finish(Node host)
    {
        var tree = host.GetTree();
        // Test sessions own these custom cursors. Restore ordinary shapes before the renderer shuts down.
        Input.SetDefaultCursorShape(Input.CursorShape.Arrow);
        Input.SetCustomMouseCursor(null!, Input.CursorShape.Move);
        Input.SetCustomMouseCursor(null!, Input.CursorShape.Cross);
        for (int i = 0; i < 4; i++) await host.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        if (tree.Root.GetChildren().OfType<SimDriver>().Any())
            throw new InvalidOperationException("Smoke attempted to exit with a live match scene.");

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        for (int i = 0; i < 8; i++) await host.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        GD.Print("Smoke scene cleanup complete");
    }
}
