using System.IO;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Mozg.Platform;

public sealed record ScreenCaptureResult(string FilePath, int Width, int Height, int Left, int Top, DateTimeOffset CapturedAt);

public sealed class ScreenCaptureService : IDisposable
{
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(40);
    private readonly object _frameLock = new();
    private Bitmap? _latestFrame;
    private DateTimeOffset _latestFrameAt;
    private CancellationTokenSource? _captureCancellation;
    private Task? _captureTask;
    private bool _disposed;

    public Rectangle GetVirtualScreenBounds() => SystemInformation.VirtualScreen;

    // Capture runs independently at a target cadence of 25 frames per second.
    // Frames are kept in memory; they are not written to disk 25 times per second.
    public void StartContinuousCapture()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_captureTask is { IsCompleted: false }) return;

        _captureCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _captureCancellation = cancellation;
        _captureTask = Task.Run(() => CaptureLoopAsync(cancellation.Token));
    }

    public async Task StopContinuousCaptureAsync()
    {
        var cancellation = _captureCancellation;
        if (cancellation is null) return;
        cancellation.Cancel();
        if (_captureTask is not null)
        {
            try { await _captureTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _captureTask = null;
        _captureCancellation?.Dispose();
        _captureCancellation = null;
    }

    public Bitmap? GetLatestFrame()
    {
        lock (_frameLock)
            return _latestFrame is null ? null : (Bitmap)_latestFrame.Clone();
    }

    public DateTimeOffset? LatestFrameAt
    {
        get { lock (_frameLock) return _latestFrame is null ? null : _latestFrameAt; }
    }

    public ScreenCaptureResult Capture()
    {
        var bounds = GetVirtualScreenBounds();
        if (bounds.Width <= 0 || bounds.Height <= 0)
            throw new InvalidOperationException("Windows вернула некорректный размер виртуального экрана.");

        Bitmap? bitmap = null;
        lock (_frameLock)
        {
            if (_latestFrame is not null && DateTimeOffset.Now - _latestFrameAt < TimeSpan.FromMilliseconds(250))
                bitmap = (Bitmap)_latestFrame.Clone();
        }

        bitmap ??= CaptureBitmap(bounds);
        var path = Path.Combine(AppPaths.Screenshots, $"screen-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
        using (bitmap)
            bitmap.Save(path, ImageFormat.Png);

        // Keep only a small rolling set of inference snapshots.
        var oldFrames = Directory.EnumerateFiles(AppPaths.Screenshots, "screen-*.png")
            .Where(file => !string.Equals(file, path, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetCreationTimeUtc)
            .Skip(10);
        foreach (var oldFrame in oldFrames)
        {
            try { File.Delete(oldFrame); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return new ScreenCaptureResult(path, bounds.Width, bounds.Height, bounds.Left, bounds.Top, DateTimeOffset.Now);
    }

    private async Task CaptureLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                var bounds = GetVirtualScreenBounds();
                if (bounds.Width > 0 && bounds.Height > 0)
                {
                    var frame = CaptureBitmap(bounds);
                    lock (_frameLock)
                    {
                        var previous = _latestFrame;
                        _latestFrame = frame;
                        _latestFrameAt = DateTimeOffset.Now;
                        previous?.Dispose();
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (Exception ex) when (
                ex is not OutOfMemoryException &&
                ex is not StackOverflowException &&
                ex is not AccessViolationException)
            {
                // A temporarily unavailable/locked desktop must not terminate the capture loop.
            }

            var elapsed = Stopwatch.GetElapsedTime(started);
            var remaining = FrameInterval - elapsed;
            if (remaining > TimeSpan.Zero)
                await Task.Delay(remaining, cancellationToken).ConfigureAwait(false);
            else
                await Task.Yield();
        }
    }

    private static Bitmap CaptureBitmap(Rectangle bounds)
    {
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _captureCancellation?.Cancel();
        lock (_frameLock)
        {
            _latestFrame?.Dispose();
            _latestFrame = null;
        }
        _captureCancellation?.Dispose();
    }
}
