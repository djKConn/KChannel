namespace Jellyfin.Plugin.QuasiTV.Channels;

/// <summary>
/// "Capture the next bumper": saves exactly what the plugin streams during the next bumper (plus the pre-rendered
/// file it played and the ffmpeg command) so a problem the TV shows can be inspected frame by frame.
/// </summary>
public static class Troubleshoot
{
    private static volatile bool _armed;

    public static string Dir => Path.Combine(Bumper.PrepDir, "capture");

    /// <summary>The files a capture can hold (the only names the download endpoint serves).</summary>
    public static readonly string[] Files = { "bumper-stream.ts", "bumper-prerendered.mkv", "bumper-command.txt" };

    public static bool Armed => _armed;

    public static DateTime? CapturedUtc { get; private set; }

    public static void Arm()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            foreach (var f in Files)
            {
                File.Delete(Path.Combine(Dir, f));
            }
        }
        catch (Exception)
        {
            // best effort
        }

        CapturedUtc = null;
        _armed = true;
    }

    /// <summary>Called when a bumper starts: true once per Arm (then the caller captures this bumper).</summary>
    public static bool Take()
    {
        if (!_armed)
        {
            return false;
        }

        _armed = false;
        CapturedUtc = DateTime.UtcNow;
        Directory.CreateDirectory(Dir);
        return true;
    }
}
