using System.IO;

namespace Mozg.Platform;

public static class AppPaths
{
    // The portable installer creates this marker beside Mozg.exe. All mutable data,
    // including model weights, memory, screenshots, logs and tasks, then stays on that drive.
    public static string Root
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("MOZG_HOME");
            if (!string.IsNullOrWhiteSpace(configured))
                return Path.GetFullPath(configured);

            var portableMarker = Path.Combine(AppContext.BaseDirectory, ".mozg-portable");
            if (File.Exists(portableMarker))
                return Path.Combine(AppContext.BaseDirectory, "Data");

            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mozg");
        }
    }

    public static string Screenshots => EnsureDirectory("Screenshots");
    public static string Memory => EnsureDirectory("Memory");
    public static string Models => EnsureDirectory("Models");
    public static string Logs => EnsureDirectory("Logs");

    public static string EnsureDirectory(string name)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(path);
        return path;
    }
}
