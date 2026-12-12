namespace OsuRender.Core.Audio;

public static class FfmpegHelper
{
    public static string FindFfmpeg() => FindExe(OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
    public static string FindFfprobe() => FindExe(OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");

    private static string FindExe(string name)
    {
        // 1. Next to executable
        string next = Path.Combine(AppContext.BaseDirectory, name);
        if (File.Exists(next)) return next;

        // 2. Walk up to find tools/ffmpeg/<name> (for dev and test runs)
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = Path.Combine(dir.FullName, "tools", "ffmpeg", name);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }

        // 3. Fallback to PATH
        return name;
    }
}
