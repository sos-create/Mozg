using System.IO;
namespace Mozg.Platform;

public static class AppPaths
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mozg");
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
