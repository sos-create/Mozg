using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace Mozg.Platform;

public sealed record ScreenCaptureResult(string FilePath, int Width, int Height, DateTimeOffset CapturedAt);

public sealed class ScreenCaptureService
{
    public ScreenCaptureResult Capture()
    {
        var bounds = SystemInformation.VirtualScreen;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            throw new InvalidOperationException("Windows вернула некорректный размер виртуального экрана.");

        var path = Path.Combine(AppPaths.Screenshots, $"screen-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
        using var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        bitmap.Save(path, ImageFormat.Png);
        return new ScreenCaptureResult(path, bounds.Width, bounds.Height, DateTimeOffset.Now);
    }
}
