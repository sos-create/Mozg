using System.Text;

namespace Mozg.Platform;

public sealed record WindowInfo(IntPtr Handle, string Title);

public sealed class WindowService
{
    public IReadOnlyList<WindowInfo> GetOpenWindows()
    {
        var result = new List<WindowInfo>();
        NativeMethods.EnumWindows((handle, _) =>
        {
            if (!NativeMethods.IsWindowVisible(handle)) return true;
            var length = NativeMethods.GetWindowTextLength(handle);
            if (length <= 0) return true;

            var title = new StringBuilder(length + 1);
            NativeMethods.GetWindowText(handle, title, title.Capacity);
            var value = title.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(value))
                result.Add(new WindowInfo(handle, value));
            return true;
        }, IntPtr.Zero);

        return result.OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public bool ActivateByTitle(string title)
    {
        var match = GetOpenWindows().FirstOrDefault(w =>
            w.Title.Contains(title, StringComparison.CurrentCultureIgnoreCase));
        if (match is null) return false;

        if (NativeMethods.IsIconic(match.Handle))
            NativeMethods.ShowWindow(match.Handle, NativeMethods.SW_RESTORE);
        return NativeMethods.SetForegroundWindow(match.Handle);
    }
}
