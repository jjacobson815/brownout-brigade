using Godot;
using Rts.Core.Replay;
using System.Security.Cryptography;

namespace Rts.GodotApp;

/// <summary>One local slot. Save failures, rejected loads, and new matches leave it alone.</summary>
internal static class MatchSaveSlot
{
    public static string Path => ProjectSettings.GlobalizePath("user://match.save");

    public static string FailureText(Exception error) =>
        error is ReplayValidationException && (error.Message.Contains("incompatible", StringComparison.Ordinal) ||
            error.Message.Contains("fingerprint differs", StringComparison.Ordinal))
        ? "This saved match is not compatible with this build of Brownout Brigade. It may be from an earlier version or use different game rules. It cannot be loaded. The file has been kept."
        : "Your saved match could not be read. The file may be incomplete or damaged. You can start a new match or keep the file for troubleshooting.";

    public static void MarkFinished(string digest)
    {
        // A different saved match must survive a win/loss, even when the original
        // file was replaced outside the game. Never delete a rejected save.
        try
        {
            string path = Path;
            if (!File.Exists(path)) return;
            using (var stream = File.OpenRead(path))
            {
                if (stream.Length > MatchSaveSession.MaxSaveBytes ||
                    Convert.ToHexString(SHA256.HashData(stream)) != digest) return;
            }
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning("Could not retire the completed saved match: " + error.Message);
        }
    }
}
